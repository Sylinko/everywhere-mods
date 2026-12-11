using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Threading.Channels;
using System.Windows.Input;
using Windows.Devices.Enumeration;
using Windows.Globalization;
using Windows.Media.SpeechRecognition;
using Avalonia.Controls.Notifications;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.Input;
using Everywhere.Collections;
using Everywhere.Common.Notification;
using Everywhere.Configuration;
using Everywhere.I18N;
using Everywhere.Mods.Speech.Abstractions;
using Everywhere.Mods.Speech.Configuration;
using Everywhere.Mods.Speech.I18N;
using Everywhere.Mods.Speech.Views;
using Microsoft.Extensions.Logging;
using ZLinq;

namespace Everywhere.Mods.Speech.Windows;

/// <summary>
/// Windows native speech recognition engine backed by <see cref="SpeechRecognizer"/>.
/// </summary>
internal sealed class WinRTSpeechRecognitionEngine : ISpeechRecognitionEngine, IDisposable
{
    public const string EngineId = "winrt";

    public string Id => EngineId;

    public SpeechRecognitionEngineDescriptor Descriptor { get; }

    public bool IsSupported => SupportedLanguages.Count > 0;

    public IReadOnlyList<string> SupportedLanguages { get; }

    public IReadOnlyBindableList<DynamicNotification> Notifications => _notificationManager.Notifications;

    private readonly SpeechSettings _settings;
    private readonly DynamicNotificationManager _notificationManager;
    private readonly ILauncher _launcher;
    private readonly ILogger<WinRTSpeechRecognitionEngine> _logger;
    private readonly List<Language> _topicLanguages;

    public WinRTSpeechRecognitionEngine(
        SpeechSettings settings,
        IKeyValueStorage keyValueStorage,
        ILauncher launcher,
        ILogger<WinRTSpeechRecognitionEngine> logger
    )
    {
        _settings = settings;
        _notificationManager = new DynamicNotificationManager(keyValueStorage, "Speech.WinRT");
        _launcher = launcher;
        _logger = logger;

        try
        {
            _topicLanguages = RunOutsideModContext(static () => SpeechRecognizer.SupportedTopicLanguages?.ToList() ?? []);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to query Windows SpeechRecognizer supported topic languages.");
            _topicLanguages = [];
        }

        SupportedLanguages = _topicLanguages
            .AsValueEnumerable()
            .Select(language => language.LanguageTag)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Descriptor = new SpeechRecognitionEngineDescriptor(
            new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Name),
            new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Description),
            SpeechRecognitionCapabilities.SystemNative,
            SupportedLanguages);

        if (IsSupported)
        {
            PushEnablePrivacyPolicyNotification(isRequired: false);
        }
        else
        {
            PushNoSupportedLanguagesNotification();
        }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSupported) return;

        try
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.AudioCapture).AsTask(cancellationToken).ConfigureAwait(false);
            if (devices is not { Count: > 0 })
            {
                _notificationManager.Push(
                    new DynamicNotificationDescriptor(
                        "no_microphone",
                        new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_NoMicrophone),
                        NotificationType.Warning,
                        ActionButtonContentKey: new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_OpenSettings),
                        ActionCommand: CreateOpenSettingsCommand("ms-settings:sound")));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to enumerate Windows audio capture devices.");
        }
    }

    public async Task<ISpeechRecognitionSession> CreateSessionAsync(
        SpeechRecognitionRequest request,
        CancellationToken cancellationToken = default
    )
    {
        if (!IsSupported)
        {
            PushNoSupportedLanguagesNotification();
            throw new SpeechEngineNotReadyException(
                Id,
                new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Name),
                new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_NoSupportedLanguages),
                new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_OpenSettings));
        }

        var language = ResolveLanguage(request.Language);
        if (language is null)
        {
            PushUnsupportedLanguageNotification(request.Language ?? string.Empty);
            throw new SpeechEngineNotReadyException(
                Id,
                new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Name),
                new FormattedDynamicLocaleKey(
                    LocaleKey.WinRTSpeechRecognitionEngine_Notification_UnsupportedLanguage,
                    new DirectLocaleKey(request.Language ?? string.Empty)),
                new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_OpenSettings));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var recognizer = new SpeechRecognizer(language);

        try
        {
            recognizer.Constraints.Add(new SpeechRecognitionTopicConstraint(SpeechRecognitionScenario.Dictation, "dictation"));
            cancellationToken.ThrowIfCancellationRequested();

            var compilation = await recognizer.CompileConstraintsAsync().AsTask(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (compilation?.Status != SpeechRecognitionResultStatus.Success)
            {
                PushConstraintCompilationNotification(compilation?.Status.ToString() ?? "Unknown");
                throw new InvalidOperationException($"Failed to compile Windows speech recognition constraints: {compilation?.Status}");
            }

            return new Session(this, recognizer);
        }
        catch
        {
            recognizer.Dispose();
            throw;
        }
    }

    private Language? ResolveLanguage(string? requestedLanguage)
    {
        var effectiveLanguage = !string.IsNullOrWhiteSpace(requestedLanguage)
            ? requestedLanguage
            : _settings.NativeEngineLanguage;
        if (!string.IsNullOrWhiteSpace(effectiveLanguage))
        {
            return MatchLanguage(effectiveLanguage);
        }

        var currentLocaleTag = MapLocaleToBcp47(LocaleManager.CurrentLocale);
        return MatchLanguage(currentLocaleTag)
            ?? MatchLanguage(RunOutsideModContext(static () => SpeechRecognizer.SystemSpeechLanguage?.LanguageTag))
            ?? _topicLanguages.FirstOrDefault();
    }

    private Language? MatchLanguage(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;

        var trimmed = tag.Trim();
        var exact = _topicLanguages.FirstOrDefault(l => string.Equals(l.LanguageTag, trimmed, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;

        var primary = trimmed.Split(['-', '_'], 2, StringSplitOptions.RemoveEmptyEntries)[0];
        return _topicLanguages.FirstOrDefault(l =>
            l.LanguageTag.StartsWith(primary + "-", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(l.LanguageTag, primary, StringComparison.OrdinalIgnoreCase));
    }

    private static string MapLocaleToBcp47(LocaleName locale) =>
        locale switch
        {
            LocaleName.En => "en-US",
            LocaleName.Ko => "ko-KR",
            LocaleName.Ru => "ru-RU",
            LocaleName.ZhHans => "zh-Hans-CN",
            LocaleName.Fr => "fr-FR",
            LocaleName.ZhHantHk => "zh-Hant-HK",
            LocaleName.ZhHant => "zh-Hant-TW",
            LocaleName.Tr => "tr-TR",
            LocaleName.De => "de-DE",
            LocaleName.It => "it-IT",
            LocaleName.Es => "es-ES",
            LocaleName.Ja => "ja-JP",
            _ => "en-US"
        };

    private void PushEnablePrivacyPolicyNotification(bool isRequired)
    {
        _notificationManager.Push(
            new DynamicNotificationDescriptor(
                isRequired ? "enable_privacy_policy" : "check_privacy_policy",
                new DynamicLocaleKey(
                    isRequired
                        ? LocaleKey.WinRTSpeechRecognitionEngine_Notification_EnableSpeechPrivacyPolicy
                        : LocaleKey.WinRTSpeechRecognitionEngine_Notification_CheckSpeechPrivacyPolicy),
                isRequired ? NotificationType.Error : NotificationType.Warning,
                ActionButtonContentKey: new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_OpenSettings),
                ActionCommand: CreateOpenSettingsCommand("ms-settings:privacy-speech")));
    }

    private void PushNoSupportedLanguagesNotification()
    {
        _notificationManager.Push(
            new DynamicNotificationDescriptor(
                "no_supported_languages",
                new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_NoSupportedLanguages),
                NotificationType.Warning,
                ActionButtonContentKey: new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_OpenSettings),
                ActionCommand: CreateOpenSettingsCommand("ms-settings:regionlanguage")));
    }

    private void PushUnsupportedLanguageNotification(string languageTag)
    {
        _notificationManager.Push(
            new DynamicNotificationDescriptor(
                $"unsupported_language_{languageTag}",
                new FormattedDynamicLocaleKey(
                    LocaleKey.WinRTSpeechRecognitionEngine_Notification_UnsupportedLanguage,
                    new DirectLocaleKey(languageTag)),
                NotificationType.Warning,
                ForceShow: true,
                ActionButtonContentKey: new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_OpenSettings),
                ActionCommand: CreateOpenSettingsCommand("ms-settings:regionlanguage")));
    }

    private void PushConstraintCompilationNotification(string detail)
    {
        _notificationManager.Push(
            new DynamicNotificationDescriptor(
                "constraint_compilation_failed",
                new FormattedDynamicLocaleKey(
                    LocaleKey.WinRTSpeechRecognitionEngine_Notification_ConstraintCompilationFailed,
                    new DirectLocaleKey(detail)),
                NotificationType.Error,
                ForceShow: true,
                ActionButtonContentKey: new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_OpenSettings),
                ActionCommand: CreateOpenSettingsCommand("ms-settings:speech")));
    }

    private void PushRecognitionStatusNotification(SpeechRecognitionResultStatus status)
    {
        switch (status)
        {
            case SpeechRecognitionResultStatus.MicrophoneUnavailable:
                _notificationManager.Push(
                    new DynamicNotificationDescriptor(
                        "microphone_unavailable",
                        new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_MicrophoneUnavailable),
                        NotificationType.Warning,
                        ForceShow: true,
                        ActionButtonContentKey: new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_OpenSettings),
                        ActionCommand: CreateOpenSettingsCommand("ms-settings:privacy-microphone")));
                break;
            case SpeechRecognitionResultStatus.TopicLanguageNotSupported:
                _notificationManager.Push(
                    new DynamicNotificationDescriptor(
                        "topic_language_not_supported",
                        new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_TopicLanguageNotSupported),
                        NotificationType.Warning,
                        ForceShow: true,
                        ActionButtonContentKey: new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_OpenSettings),
                        ActionCommand: CreateOpenSettingsCommand("ms-settings:regionlanguage")));
                break;
            case SpeechRecognitionResultStatus.NetworkFailure:
                _notificationManager.Push(
                    new DynamicNotificationDescriptor(
                        "network_failure",
                        new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_NetworkFailure),
                        NotificationType.Warning,
                        ForceShow: true,
                        ActionButtonContentKey: new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_OpenSettings),
                        ActionCommand: CreateOpenSettingsCommand("ms-settings:speech")));
                break;
        }
    }

    private ICommand CreateOpenSettingsCommand(string uri) =>
        new AsyncRelayCommand(() => _launcher.LaunchUriAsync(new Uri(uri)));

    public SettingsItems CreateSettingsItems() =>
        new WinRTSpeechSettings(_settings, SupportedLanguages, _launcher).SettingsItems;

    public void Dispose()
    {
        _topicLanguages.Clear();
        _notificationManager.Dispose();
    }

    private static T RunOutsideModContext<T>(Func<T> action)
    {
        using var contextualReflection = AssemblyLoadContext.EnterContextualReflection(null);
        if (ExecutionContext.IsFlowSuppressed())
        {
            return action();
        }

        using var suppressedFlow = ExecutionContext.SuppressFlow();
        return action();
    }

    private sealed class Session : ISystemHostedSpeechRecognitionSession
    {
        private readonly WinRTSpeechRecognitionEngine _engine;
        private readonly SpeechRecognizer _speechRecognizer;
        private readonly Channel<SpeechRecognitionUpdate> _updates = Channel.CreateUnbounded<SpeechRecognitionUpdate>(
            new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });

        private int _isCompleted;
        private int _isDisposed;

        public Session(WinRTSpeechRecognitionEngine engine, SpeechRecognizer speechRecognizer)
        {
            _engine = engine;
            _speechRecognizer = speechRecognizer;

            _speechRecognizer.HypothesisGenerated += (_, args) =>
            {
                var text = args.Hypothesis?.Text;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Partial(text));
                }
            };

            _speechRecognizer.RecognitionQualityDegrading += (_, args) =>
            {
                _updates.Writer.TryWrite(
                    new SpeechRecognitionUpdate.Diagnostic(
                        $"Windows speech recognition quality is degrading: {args.Problem}.",
                        LogLevel.Debug));
            };

            _speechRecognizer.ContinuousRecognitionSession.ResultGenerated += (_, args) =>
            {
                var result = args.Result;
                if (result.Status == SpeechRecognitionResultStatus.Success && !string.IsNullOrWhiteSpace(result.Text))
                {
                    _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Committed(result.Text));
                }
                else if (result.Status != SpeechRecognitionResultStatus.Success)
                {
                    _engine.PushRecognitionStatusNotification(result.Status);
                    _updates.Writer.TryWrite(
                        new SpeechRecognitionUpdate.Diagnostic(
                            $"Windows speech recognition result status: {result.Status}.",
                            MapLogLevel(result.Status)));
                }
            };

            _speechRecognizer.ContinuousRecognitionSession.Completed += (_, args) =>
            {
                if (args.Status != SpeechRecognitionResultStatus.Success)
                {
                    _engine.PushRecognitionStatusNotification(args.Status);
                    _updates.Writer.TryWrite(
                        new SpeechRecognitionUpdate.Diagnostic(
                            $"Windows speech recognition completed with status: {args.Status}.",
                            MapLogLevel(args.Status)));
                }

                _updates.Writer.TryWrite(new SpeechRecognitionUpdate.Completed());
                _updates.Writer.TryComplete();
            };
        }

        public async IAsyncEnumerable<SpeechRecognitionUpdate> RecognizeAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await _speechRecognizer.ContinuousRecognitionSession.StartAsync().AsTask(cancellationToken).ConfigureAwait(false);
            }
            catch (COMException ex) when (ex.ErrorCode == unchecked((int)0x80045509))
            {
                _engine.PushEnablePrivacyPolicyNotification(isRequired: true);
                throw new SpeechEngineNotReadyException(
                    _engine.Id,
                    new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Name),
                    new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_EnableSpeechPrivacyPolicy),
                    new DynamicLocaleKey(LocaleKey.WinRTSpeechRecognitionEngine_Notification_OpenSettings),
                    shouldOpenSettings: true,
                    innerException: ex);
            }

            yield return new SpeechRecognitionUpdate.Started();

            await foreach (var update in _updates.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return update;
            }
        }

        public async ValueTask CompleteAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _isCompleted, 1) != 0) return;

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _speechRecognizer.ContinuousRecognitionSession.StopAsync().AsTask(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _updates.Writer.TryComplete();
            }
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) != 0) return default;

            _updates.Writer.TryComplete();
            _speechRecognizer.Dispose();
            return default;
        }

        private static LogLevel MapLogLevel(SpeechRecognitionResultStatus status) =>
            status switch
            {
                SpeechRecognitionResultStatus.Success => LogLevel.Information,
                SpeechRecognitionResultStatus.UserCanceled => LogLevel.Information,
                SpeechRecognitionResultStatus.TimeoutExceeded => LogLevel.Debug,
                SpeechRecognitionResultStatus.NetworkFailure => LogLevel.Warning,
                SpeechRecognitionResultStatus.MicrophoneUnavailable => LogLevel.Warning,
                SpeechRecognitionResultStatus.TopicLanguageNotSupported => LogLevel.Warning,
                _ => LogLevel.Information
            };
    }
}

[GeneratedSettingsItems]
internal sealed partial class WinRTSpeechSettings(
    SpeechSettings settings,
    IReadOnlyList<string> supportedLanguages,
    ILauncher launcher
)
{
    private static readonly Uri SpeechSettingsUri = new("ms-settings:speech");

    [DynamicLocaleKey(
        LocaleKey.NativeSpeechSettings_Language_Header,
        LocaleKey.NativeSpeechSettings_Language_Description)]
    [SettingsItem(Group = LocaleKey.WinRTSpeechSettings_Group, Index = 0)]
    public SettingsControl<SystemSpeechLanguageSelectorControl> LanguageSelectorControl => new(
        () => new SystemSpeechLanguageSelectorControl(settings, supportedLanguages, launcher, SpeechSettingsUri),
        isCacheEnabled: false);
}
