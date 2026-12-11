using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using System.Windows.Input;
using Avalonia.Controls.Notifications;
using Avalonia.Platform.Storage;
using AVFoundation;
using CommunityToolkit.Mvvm.Input;
using Everywhere.Collections;
using Everywhere.Common.Notification;
using Everywhere.Configuration;
using Everywhere.Extensions;
using Everywhere.I18N;
using Everywhere.Mods.Speech.Abstractions;
using Everywhere.Mods.Speech.Abstractions.Audio;
using Everywhere.Mods.Speech.Configuration;
using Everywhere.Mods.Speech.I18N;
using Everywhere.Mods.Speech.Views;
using Foundation;
using Microsoft.Extensions.Logging;
using Speech;

namespace Everywhere.Mods.Speech.MacOS;

/// <summary>
/// macOS native speech recognition engine backed by <see cref="SFSpeechRecognizer"/>,
/// fed directly by the shared microphone capture pipeline so device selection and waveforms stay unified.
/// </summary>
internal sealed class AppleSpeechRecognitionEngine : ISpeechRecognitionEngine, IDisposable
{
    public const string EngineId = "apple-speech";

    internal const string KeyboardSettingsUri = "x-apple.systempreferences:com.apple.Keyboard-Settings.extension";
    private const string SpeechPrivacySettingsUri = "x-apple.systempreferences:com.apple.preference.security?Privacy_SpeechRecognition";

    public string Id => EngineId;

    public SpeechRecognitionEngineDescriptor Descriptor { get; }

    public bool IsSupported { get; }

    public IReadOnlyList<string> SupportedLanguages { get; }

    public IReadOnlyBindableList<DynamicNotification> Notifications => _notificationManager.Notifications;

    private readonly SpeechSettings _settings;
    private readonly DynamicNotificationManager _notificationManager;
    private readonly ILauncher _launcher;
    private readonly ILogger<AppleSpeechRecognitionEngine> _logger;

    public AppleSpeechRecognitionEngine(
        SpeechSettings settings,
        IKeyValueStorage keyValueStorage,
        ILauncher launcher,
        ILogger<AppleSpeechRecognitionEngine> logger
    )
    {
        _settings = settings;
        _notificationManager = new DynamicNotificationManager(keyValueStorage, "Speech.Apple");
        _launcher = launcher;
        _logger = logger;

        SupportedLanguages = SFSpeechRecognizer.SupportedLocales
            .ToArray()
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

        if (IsSupported)
        {
            PushEnableDictationNotification(isRequired: false);
        }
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
                    ForceShow: true,
                    ActionButtonContentKey: new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Notification_OpenSettings),
                    ActionCommand: CreateOpenSettingsCommand(SpeechPrivacySettingsUri)));
            throw new SpeechEngineNotReadyException(
                Id,
                new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Name),
                new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Notification_PermissionDenied),
                new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Notification_OpenSettings));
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

        return new Session(this, recognizer, _logger);
    }

    private void PushEnableDictationNotification(bool isRequired)
    {
        _notificationManager.Push(
            new DynamicNotificationDescriptor(
                isRequired ? "enable_dictation" : "check_dictation",
                new DynamicLocaleKey(
                    isRequired
                        ? LocaleKey.AppleSpeechRecognitionEngine_Notification_EnableDictation
                        : LocaleKey.AppleSpeechRecognitionEngine_Notification_CheckDictation),
                isRequired ? NotificationType.Error : NotificationType.Warning,
                ForceShow: isRequired,
                ActionButtonContentKey: new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Notification_OpenSettings),
                ActionCommand: CreateOpenSettingsCommand(KeyboardSettingsUri)));
    }

    private ICommand CreateOpenSettingsCommand(string uri) =>
        new AsyncRelayCommand(() => _launcher.LaunchUriAsync(new Uri(uri)));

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
        new AppleSpeechSettings(_settings, SupportedLanguages, _launcher).SettingsItems;

    public void Dispose()
    {
        _notificationManager.Dispose();
    }

    private sealed class Session : IStreamingSpeechRecognitionSession
    {
        private static readonly TimeSpan PauseCommitDelay = TimeSpan.FromMilliseconds(1800);
        private static readonly TimeSpan MaxTaskDuration = TimeSpan.FromSeconds(50);
        private static readonly TimeSpan FinalizationTimeout = TimeSpan.FromSeconds(2);

        private readonly AppleSpeechRecognitionEngine _engine;
        private readonly SFSpeechRecognizer _recognizer;
        private readonly AVAudioFormat _audioFormat;
        private readonly Channel<SpeechRecognitionUpdate> _updates = Channel.CreateUnbounded<SpeechRecognitionUpdate>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        private readonly Lock _requestGate = new();
        private readonly ILogger _logger;

        private SFSpeechAudioBufferRecognitionRequest? _recognitionRequest;
        private SFSpeechRecognitionTask? _task;
        private CancellationTokenSource? _pauseCommitCts;
        private CancellationTokenSource? _finalizationTimeoutCts;
        private CancellationToken _sessionToken;
        private string _latestTranscription = string.Empty;
        private long _taskGeneration;
        private long _taskStartedTimestamp;
        private bool _hasEndedAudio;
        private int _isCompleted;
        private int _isDisposed;

        public MicrophoneCaptureOptions CaptureOptions { get; } = new(SampleRate: 16000, Channels: 1, PeriodSizeInFrames: 320);

        public Session(AppleSpeechRecognitionEngine engine, SFSpeechRecognizer recognizer, ILogger logger)
        {
            _engine = engine;
            _recognizer = recognizer;
            _logger = logger;
            _audioFormat = new AVAudioFormat(AVAudioCommonFormat.PCMFloat32, 16000, 1, interleaved: false);
        }

        public async IAsyncEnumerable<SpeechRecognitionUpdate> RecognizeAsync(
            IAsyncEnumerable<AudioFrame> input,
            [EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            _sessionToken = cancellationToken;
            lock (_requestGate)
            {
                StartNextRecognitionTaskLocked();
            }

            using var feedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            yield return new SpeechRecognitionUpdate.Started();

            var feedTask = FeedAudioAsync(input, feedCts.Token);
            try
            {
                await foreach (var update in _updates.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                {
                    yield return update;
                }
            }
            finally
            {
                await feedCts.CancelAsync().ConfigureAwait(false);
                try
                {
                    await feedTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Normal teardown after recognition completes or fails.
                }
            }
        }

        private SFSpeechAudioBufferRecognitionRequest CreateRecognitionRequest()
        {
            var request = new SFSpeechAudioBufferRecognitionRequest
            {
                ShouldReportPartialResults = true,
                TaskHint = SFSpeechRecognitionTaskHint.Dictation
            };
            if (OperatingSystem.IsMacOSVersionAtLeast(13))
            {
                request.AddsPunctuation = true;
            }
            if (_recognizer.SupportsOnDeviceRecognition)
            {
                request.RequiresOnDeviceRecognition = true;
            }

            return request;
        }

        private void StartNextRecognitionTaskLocked()
        {
            if (Volatile.Read(ref _isDisposed) != 0 ||
                Volatile.Read(ref _isCompleted) != 0 ||
                _sessionToken.IsCancellationRequested)
            {
                return;
            }

            var generation = Interlocked.Increment(ref _taskGeneration);
            _hasEndedAudio = false;
            Volatile.Write(ref _taskStartedTimestamp, Stopwatch.GetTimestamp());

            var request = CreateRecognitionRequest();
            _recognitionRequest = request;
            _task = _recognizer.GetRecognitionTask(
                request,
                (result, error) => HandleRecognitionCallback(generation, result, error));
        }

        private void RotateRecognitionTask(bool shouldCommitPending, long? expectedGeneration = null)
        {
            CancelPauseCommit();

            SFSpeechRecognitionTask? oldTask;
            SFSpeechAudioBufferRecognitionRequest? oldRequest;
            lock (_requestGate)
            {
                if (expectedGeneration is { } expected && Volatile.Read(ref _taskGeneration) != expected) return;
                if (Volatile.Read(ref _isDisposed) != 0 ||
                    Volatile.Read(ref _isCompleted) != 0 ||
                    _sessionToken.IsCancellationRequested)
                {
                    return;
                }

                if (shouldCommitPending)
                {
                    var pending = Interlocked.Exchange(ref _latestTranscription, string.Empty);
                    if (!string.IsNullOrWhiteSpace(pending))
                    {
                        _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Committed(pending));
                    }

                    _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Reset());
                }

                oldTask = _task;
                oldRequest = _recognitionRequest;
                _task = null;
                _recognitionRequest = null;
                _hasEndedAudio = true;

                StartNextRecognitionTaskLocked();
            }

            DisposeDetachedTask(oldTask, oldRequest);
        }

        private void HandleRecognitionCallback(long generation, SFSpeechRecognitionResult? result, NSError? error)
        {
            if (Volatile.Read(ref _taskGeneration) != generation) return;

            if (result is not null)
            {
                var text = result.BestTranscription.FormattedString ?? string.Empty;
                _logger.LogDebug(
                    "Apple speech callback (gen={Generation}, final={IsFinal}, length={Length}).",
                    generation,
                    result.Final,
                    text.Length);

                if (result.Final)
                {
                    Volatile.Write(ref _latestTranscription, text);
                    var isSessionEnding = Volatile.Read(ref _isCompleted) != 0 ||
                        Volatile.Read(ref _isDisposed) != 0 ||
                        _sessionToken.IsCancellationRequested;
                    if (isSessionEnding)
                    {
                        CancelPauseCommit();
                        CancelFinalizationTimeout();
                        var pending = Interlocked.Exchange(ref _latestTranscription, string.Empty);
                        if (!string.IsNullOrWhiteSpace(pending))
                        {
                            _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Committed(pending));
                        }

                        _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Completed());
                        _updates.Writer.TryComplete();
                    }
                    else
                    {
                        RotateRecognitionTask(shouldCommitPending: true, expectedGeneration: generation);
                    }

                    return;
                }

                var previous = Interlocked.Exchange(ref _latestTranscription, text);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Partial(text));
                    if (!string.Equals(previous, text, StringComparison.Ordinal))
                    {
                        SchedulePauseCommit(generation);
                    }
                }
            }

            if (error is not null)
            {
                if (Volatile.Read(ref _taskGeneration) != generation) return;

                CancelPauseCommit();

                if (IsDictationDisabledError(error))
                {
                    CancelFinalizationTimeout();
                    _logger.LogWarning(
                        "Apple speech recognition unavailable because Siri and Dictation are disabled ({Domain}:{Code}): {Error}",
                        error.Domain,
                        error.Code,
                        error.LocalizedDescription);
                    _engine.PushEnableDictationNotification(isRequired: true);
                    _updates.Writer.TryComplete(
                        new SpeechEngineNotReadyException(
                            _engine.Id,
                            new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Name),
                            new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Notification_EnableDictation),
                            new DynamicLocaleKey(LocaleKey.AppleSpeechRecognitionEngine_Notification_OpenSettings),
                            shouldOpenSettings: true));
                    return;
                }

                var isStopping = Volatile.Read(ref _isCompleted) != 0 ||
                    Volatile.Read(ref _isDisposed) != 0 ||
                    _sessionToken.IsCancellationRequested;
                var isBenignEnd = isStopping || IsBenignRecognitionEndError(error);

                if (!isStopping && isBenignEnd)
                {
                    _logger.LogDebug(
                        "Apple speech task ended during active session ({Domain}:{Code}); rotating: {Error}",
                        error.Domain,
                        error.Code,
                        error.LocalizedDescription);
                    RotateRecognitionTask(shouldCommitPending: true, expectedGeneration: generation);
                    return;
                }

                CancelFinalizationTimeout();
                var pending = Interlocked.Exchange(ref _latestTranscription, string.Empty);
                if (!string.IsNullOrWhiteSpace(pending))
                {
                    _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Committed(pending));
                }

                if (isStopping)
                {
                    _logger.LogDebug(
                        "Apple speech recognition ended ({Domain}:{Code}): {Error}",
                        error.Domain,
                        error.Code,
                        error.LocalizedDescription);
                    _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Completed());
                    _updates.Writer.TryComplete();
                }
                else
                {
                    _logger.LogWarning(
                        "Apple speech recognition failed ({Domain}:{Code}): {Error}",
                        error.Domain,
                        error.Code,
                        error.LocalizedDescription);
                    _updates.Writer.TryComplete(new InvalidOperationException(error.LocalizedDescription));
                }
            }
        }

        private async Task FeedAudioAsync(IAsyncEnumerable<AudioFrame> input, CancellationToken cancellationToken)
        {
            try
            {
                await foreach (var frame in input.WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    if (Volatile.Read(ref _isCompleted) != 0 || Volatile.Read(ref _isDisposed) != 0) break;
                    if (frame.Samples.IsEmpty) continue;

                    var activeGeneration = Volatile.Read(ref _taskGeneration);
                    var started = Volatile.Read(ref _taskStartedTimestamp);
                    if (started != 0 && Stopwatch.GetElapsedTime(started) >= MaxTaskDuration)
                    {
                        RotateRecognitionTask(shouldCommitPending: true, expectedGeneration: activeGeneration);
                    }

                    using var pcmBuffer = new AVAudioPcmBuffer(_audioFormat, (uint)frame.Samples.Length);
                    pcmBuffer.FrameLength = (uint)frame.Samples.Length;
                    var channelData = pcmBuffer.FloatChannelData;
                    if (channelData == nint.Zero) continue;

                    var destinationPtr = Marshal.ReadIntPtr(channelData, 0);
                    if (destinationPtr == nint.Zero) continue;

                    unsafe
                    {
                        frame.Samples.Span.CopyTo(new Span<float>((void*)destinationPtr, frame.Samples.Length));
                    }

                    if (!TryAppendAudioBuffer(pcmBuffer)) break;
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                EndAudioOnce();
            }
        }

        private bool TryAppendAudioBuffer(AVAudioPcmBuffer pcmBuffer)
        {
            lock (_requestGate)
            {
                if (Volatile.Read(ref _isCompleted) != 0 || Volatile.Read(ref _isDisposed) != 0)
                {
                    return false;
                }

                if (_recognitionRequest is null || _hasEndedAudio)
                {
                    return true;
                }

                _recognitionRequest.Append(pcmBuffer);
                return true;
            }
        }

        public ValueTask CompleteAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _isCompleted, 1) == 0)
            {
                CancelPauseCommit();
                EndAudioOnce();
                lock (_requestGate)
                {
                    if (Volatile.Read(ref _isDisposed) == 0)
                    {
                        _task?.Finish();
                    }
                }

                var timeoutCts = new CancellationTokenSource();
                var previous = Interlocked.Exchange(ref _finalizationTimeoutCts, timeoutCts);
                previous?.Cancel();
                previous?.Dispose();
                CompleteAfterTimeoutAsync(timeoutCts.Token).Detach();
            }

            return default;
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) != 0) return default;

            CancelPauseCommit();
            CancelFinalizationTimeout();

            SFSpeechRecognitionTask? task;
            SFSpeechAudioBufferRecognitionRequest? request;
            lock (_requestGate)
            {
                Interlocked.Increment(ref _taskGeneration);
                _hasEndedAudio = true;
                task = _task;
                request = _recognitionRequest;
                _task = null;
                _recognitionRequest = null;
                _audioFormat.Dispose();
                _recognizer.Dispose();
            }

            DisposeDetachedTask(task, request);
            _updates.Writer.TryComplete();
            return default;
        }

        private void EndAudioOnce()
        {
            lock (_requestGate)
            {
                if (_hasEndedAudio || Volatile.Read(ref _isDisposed) != 0 || _recognitionRequest is null) return;

                _hasEndedAudio = true;
                _recognitionRequest.EndAudio();
            }
        }

        private void SchedulePauseCommit(long generation)
        {
            if (Volatile.Read(ref _isCompleted) != 0 || Volatile.Read(ref _isDisposed) != 0) return;

            var pauseCts = new CancellationTokenSource();
            var previous = Interlocked.Exchange(ref _pauseCommitCts, pauseCts);
            if (previous is not null)
            {
                previous.Cancel();
                previous.Dispose();
            }

            if (Volatile.Read(ref _isCompleted) != 0 || Volatile.Read(ref _isDisposed) != 0)
            {
                CancelPauseCommit();
                return;
            }

            CommitAfterPauseAsync(generation, pauseCts.Token).Detach();
        }

        private void CancelPauseCommit()
        {
            var pauseCts = Interlocked.Exchange(ref _pauseCommitCts, null);
            if (pauseCts is null) return;

            pauseCts.Cancel();
            pauseCts.Dispose();
        }

        private async Task CommitAfterPauseAsync(long generation, CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(PauseCommitDelay, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }

            if (Volatile.Read(ref _isCompleted) != 0 ||
                Volatile.Read(ref _isDisposed) != 0 ||
                _sessionToken.IsCancellationRequested ||
                Volatile.Read(ref _taskGeneration) != generation)
            {
                return;
            }

            RotateRecognitionTask(shouldCommitPending: true, expectedGeneration: generation);
        }

        private void CancelFinalizationTimeout()
        {
            var timeoutCts = Interlocked.Exchange(ref _finalizationTimeoutCts, null);
            if (timeoutCts is null) return;

            timeoutCts.Cancel();
            timeoutCts.Dispose();
        }

        private async Task CompleteAfterTimeoutAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(FinalizationTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }

            if (Volatile.Read(ref _isDisposed) != 0 || cancellationToken.IsCancellationRequested) return;

            var pending = Interlocked.Exchange(ref _latestTranscription, string.Empty);
            if (!string.IsNullOrWhiteSpace(pending))
            {
                _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Committed(pending));
            }

            _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Completed());
            _updates.Writer.TryComplete();
        }

        private static void DisposeDetachedTask(SFSpeechRecognitionTask? task, SFSpeechAudioBufferRecognitionRequest? request)
        {
            try
            {
                request?.EndAudio();
            }
            catch
            {
                // Ignore teardown races on detached recognition requests.
            }

            try
            {
                task?.Cancel();
                task?.Dispose();
            }
            catch
            {
                // Ignore teardown races on detached recognition tasks.
            }

            try
            {
                request?.Dispose();
            }
            catch
            {
                // Ignore teardown races on detached recognition requests.
            }
        }

        private static bool IsDictationDisabledError(NSError error) =>
            ((string.Equals(error.Domain, "kLSRErrorDomain", StringComparison.Ordinal) ||
              string.Equals(error.Domain, "kAFAssistantErrorDomain", StringComparison.Ordinal)) &&
             error.Code == 201) ||
            error.LocalizedDescription.Contains("Siri and Dictation", StringComparison.OrdinalIgnoreCase);

        private static bool IsBenignRecognitionEndError(NSError error) =>
            string.Equals(error.Domain, "kAFAssistantErrorDomain", StringComparison.Ordinal) &&
            error.Code is 203 or 216 or 301 or 1110;
    }
}

[GeneratedSettingsItems]
internal sealed partial class AppleSpeechSettings(
    SpeechSettings settings,
    IReadOnlyList<string> supportedLanguages,
    ILauncher launcher
)
{
    private static readonly Uri KeyboardSettingsUri = new(AppleSpeechRecognitionEngine.KeyboardSettingsUri);

    [DynamicLocaleKey(
        LocaleKey.NativeSpeechSettings_Language_Header,
        LocaleKey.NativeSpeechSettings_Language_Description)]
    [SettingsItem(Group = LocaleKey.AppleSpeechSettings_Group, Index = 0)]
    public SettingsControl<SystemSpeechLanguageSelectorControl> LanguageSelectorControl => new(
        () => new SystemSpeechLanguageSelectorControl(settings, supportedLanguages, launcher, KeyboardSettingsUri),
        isCacheEnabled: false);
}
