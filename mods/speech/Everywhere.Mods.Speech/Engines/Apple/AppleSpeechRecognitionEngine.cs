#if MACOS
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Avalonia.Controls.Notifications;
using AVFoundation;
using Everywhere.Collections;
using Everywhere.Common.Notification;
using Everywhere.Configuration;
using Everywhere.I18N;
using Everywhere.Mods.Speech.Abstractions;
using Everywhere.Mods.Speech.Abstractions.Audio;
using Everywhere.Mods.Speech.Configuration;
using Everywhere.Mods.Speech.I18N;
using Everywhere.Mods.Speech.Views;
using Foundation;
using Microsoft.Extensions.Logging;
using Speech;

namespace Everywhere.Mods.Speech.Engines.Apple;

/// <summary>
/// macOS native speech recognition engine backed by <see cref="SFSpeechRecognizer"/>,
/// fed directly by the shared microphone capture pipeline so device selection and waveforms stay unified.
/// </summary>
internal sealed class AppleSpeechRecognitionEngine : ISpeechRecognitionEngine, IDisposable
{
    public const string EngineId = "apple-speech";

    public string Id => EngineId;

    public SpeechRecognitionEngineDescriptor Descriptor { get; }

    public bool IsSupported { get; }

    public IReadOnlyList<string> SupportedLanguages { get; }

    public IReadOnlyBindableList<DynamicNotification> Notifications => _notificationManager.Notifications;

    private readonly SpeechSettings _settings;
    private readonly DynamicNotificationManager _notificationManager;
    private readonly ILogger<AppleSpeechRecognitionEngine> _logger;

    public AppleSpeechRecognitionEngine(
        SpeechSettings settings,
        IKeyValueStorage keyValueStorage,
        ILogger<AppleSpeechRecognitionEngine> logger
    )
    {
        _settings = settings;
        _notificationManager = new DynamicNotificationManager(keyValueStorage, "Speech.Apple");
        _logger = logger;

        SupportedLanguages = SFSpeechRecognizer.SupportedLocales
            .Select(locale => locale.LocaleIdentifier.Replace('_', '-'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        IsSupported = SupportedLanguages.Count > 0;

        Descriptor = new SpeechRecognitionEngineDescriptor(
            new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Name),
            new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Description),
            SpeechRecognitionCapabilities.SystemNative | SpeechRecognitionCapabilities.Streaming | SpeechRecognitionCapabilities.ExternalAudioCapture,
            SupportedLanguages);
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public async Task<ISpeechRecognitionSession> CreateSessionAsync(
        SpeechRecognitionRequest request,
        CancellationToken cancellationToken = default
    )
    {
        if (!IsSupported)
        {
            throw new SpeechEngineNotReadyException(
                Id,
                new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Name),
                new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Notification_Unavailable));
        }

        var authStatus = await EnsureAuthorizedAsync(cancellationToken).ConfigureAwait(false);
        if (authStatus != SFSpeechRecognizerAuthorizationStatus.Authorized)
        {
            _notificationManager.Push(
                new DynamicNotificationDescriptor(
                    "authorization_denied",
                    new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Notification_PermissionDenied),
                    NotificationType.Warning,
                    ForceShow: true));
            throw new SpeechEngineNotReadyException(
                Id,
                new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Name),
                new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Notification_PermissionDenied));
        }

        var effectiveLanguage = !string.IsNullOrWhiteSpace(request.Language)
            ? request.Language
            : _settings.NativeEngineLanguage;
        var locale = ResolveLocale(effectiveLanguage);
        var recognizer = new SFSpeechRecognizer(locale);
        if (!recognizer.Available)
        {
            recognizer.Dispose();
            throw new SpeechEngineNotReadyException(
                Id,
                new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Name),
                new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Notification_Unavailable));
        }

        return new Session(recognizer, _logger);
    }

    private static Task<SFSpeechRecognizerAuthorizationStatus> EnsureAuthorizedAsync(CancellationToken cancellationToken)
    {
        var current = SFSpeechRecognizer.AuthorizationStatus;
        if (current != SFSpeechRecognizerAuthorizationStatus.NotDetermined)
        {
            return Task.FromResult(current);
        }

        var tcs = new TaskCompletionSource<SFSpeechRecognizerAuthorizationStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        SFSpeechRecognizer.RequestAuthorization(status => tcs.TrySetResult(status));
        return tcs.Task;
    }

    private static NSLocale ResolveLocale(string? requestedLanguage)
    {
        if (!string.IsNullOrWhiteSpace(requestedLanguage))
        {
            return NSLocale.FromLocaleIdentifier(requestedLanguage.Trim());
        }

        return NSLocale.CurrentLocale;
    }

    public SettingsItems CreateSettingsItems() =>
        new AppleSpeechSettings(_settings, SupportedLanguages).SettingsItems;

    public void Dispose()
    {
        _notificationManager.Dispose();
    }

    private sealed class Session : IStreamingSpeechRecognitionSession
    {
        private readonly SFSpeechRecognizer _recognizer;
        private readonly SFSpeechAudioBufferRecognitionRequest _recognitionRequest;
        private readonly AVAudioFormat _audioFormat;
        private readonly Channel<SpeechRecognitionUpdate> _updates = Channel.CreateUnbounded<SpeechRecognitionUpdate>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        private readonly ILogger _logger;

        private SFSpeechRecognitionTask? _task;
        private string _latestTranscription = string.Empty;
        private int _isCompleted;
        private int _isDisposed;

        public MicrophoneCaptureOptions CaptureOptions { get; } = new(SampleRate: 16000, Channels: 1, PeriodSizeInFrames: 320);

        public Session(SFSpeechRecognizer recognizer, ILogger logger)
        {
            _recognizer = recognizer;
            _logger = logger;
            _audioFormat = new AVAudioFormat(AVAudioCommonFormat.PCMFloat32, 16000, 1, interleaved: false);
            _recognitionRequest = new SFSpeechAudioBufferRecognitionRequest
            {
                ShouldReportPartialResults = true
            };
            if (OperatingSystem.IsMacOSVersionAtLeast(13))
            {
                _recognitionRequest.AddsPunctuation = true;
            }
            if (recognizer.SupportsOnDeviceRecognition)
            {
                _recognitionRequest.RequiresOnDeviceRecognition = true;
            }
        }

        public async IAsyncEnumerable<SpeechRecognitionUpdate> RecognizeAsync(
            IAsyncEnumerable<AudioFrame> input,
            [EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            _task = _recognizer.GetRecognitionTask(
                _recognitionRequest,
                (result, error) =>
                {
                    if (result is not null)
                    {
                        var text = result.BestTranscription.FormattedString ?? string.Empty;
                        _latestTranscription = text;
                        if (result.Final)
                        {
                            if (!string.IsNullOrWhiteSpace(text))
                            {
                                _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Committed(text));
                                _latestTranscription = string.Empty;
                            }

                            _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Completed());
                            _updates.Writer.TryComplete();
                        }
                        else if (!string.IsNullOrWhiteSpace(text))
                        {
                            _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Partial(text));
                        }
                    }

                    if (error is not null)
                    {
                        _logger.LogDebug("Apple speech recognition ended with error: {Error}", error.LocalizedDescription);
                        if (!string.IsNullOrWhiteSpace(_latestTranscription))
                        {
                            _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Committed(_latestTranscription));
                            _latestTranscription = string.Empty;
                        }

                        _updates.Writer.TryComplete();
                    }
                });

            yield return new SpeechRecognitionUpdate.Started();

            var feedTask = FeedAudioAsync(input, cancellationToken);
            await foreach (var update in _updates.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return update;
            }

            await feedTask.ConfigureAwait(false);
        }

        private async Task FeedAudioAsync(IAsyncEnumerable<AudioFrame> input, CancellationToken cancellationToken)
        {
            try
            {
                await foreach (var frame in input.WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    if (Volatile.Read(ref _isCompleted) != 0 || frame.Samples.IsEmpty) continue;

                    using var pcmBuffer = new AVAudioPcmBuffer(_audioFormat, (uint)frame.Samples.Length);
                    pcmBuffer.FrameLength = (uint)frame.Samples.Length;
                    var channelData = pcmBuffer.FloatChannelData;
                    if (channelData != nint.Zero)
                    {
                        var destinationPtr = Marshal.ReadIntPtr(channelData, 0);
                        if (destinationPtr != nint.Zero)
                        {
                            unsafe
                            {
                                frame.Samples.Span.CopyTo(new Span<float>((void*)destinationPtr, frame.Samples.Length));
                            }

                            _recognitionRequest.Append(pcmBuffer);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                _recognitionRequest.EndAudio();
            }
        }

        public ValueTask CompleteAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _isCompleted, 1) == 0)
            {
                _recognitionRequest.EndAudio();
                _task?.Finish();
            }

            return default;
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) != 0) return default;

            _task?.Cancel();
            _task?.Dispose();
            _recognitionRequest.Dispose();
            _audioFormat.Dispose();
            _recognizer.Dispose();
            _updates.Writer.TryComplete();
            return default;
        }
    }
}

[GeneratedSettingsItems]
internal sealed partial class AppleSpeechSettings(
    SpeechSettings settings,
    IReadOnlyList<string> supportedLanguages
)
{
    [DynamicLocaleKey(
        LocaleKey.NativeSpeechSettings_Language_Header,
        LocaleKey.NativeSpeechSettings_Language_Description)]
    [SettingsItem(Group = LocaleKey.AppleSpeechSettings_Group, Index = 0)]
    public SettingsControl<SystemSpeechLanguageSelectorControl> LanguageSelectorControl => new(
        () => new SystemSpeechLanguageSelectorControl(settings, supportedLanguages, null, null),
        isCacheEnabled: false);
}
#endif
