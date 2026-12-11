using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.Notifications;
using Avalonia.Threading;
using Everywhere.Collections;
using Everywhere.Common.Notification;
using Everywhere.Configuration;
using Everywhere.I18N;
using Everywhere.Mods.Speech.Abstractions;
using Everywhere.Mods.Speech.SherpaOnnx.Configuration;
using Everywhere.Mods.Speech.SherpaOnnx.Models;
using Microsoft.Extensions.Logging;
using SherpaOnnx;

namespace Everywhere.Mods.Speech.SherpaOnnx.Engine;

/// <summary>
/// Offline streaming Zipformer speech recognition engine registered with the base Speech Recognition mod.
/// </summary>
internal sealed class SherpaOnnxSpeechRecognitionEngine : ISpeechRecognitionEngine, IDisposable
{
    public const string EngineId = "sherpa-onnx";

    private readonly SherpaOnnxSettings _settings;
    private readonly SherpaOnnxModelRegistry _registry;
    private readonly SherpaOnnxModelInstaller _installer;
    private readonly DynamicNotificationManager _notificationManager;
    private readonly ILogger<SherpaOnnxSpeechRecognitionEngine> _logger;
    private readonly Lock _stateSyncGate = new();
    private readonly Dictionary<string, SherpaOnnxModelInstallState> _lastPackageStates = new(StringComparer.OrdinalIgnoreCase);

    public string Id => EngineId;

    public SpeechRecognitionEngineDescriptor Descriptor { get; }

    public bool IsSupported { get; }

    public IReadOnlyList<string> SupportedLanguages { get; }

    public IReadOnlyBindableList<DynamicNotification> Notifications => _notificationManager.Notifications;

    public SherpaOnnxSpeechRecognitionEngine(
        SherpaOnnxSettings settings,
        SherpaOnnxModelRegistry registry,
        SherpaOnnxModelInstaller installer,
        IKeyValueStorage keyValueStorage,
        ILogger<SherpaOnnxSpeechRecognitionEngine> logger
    )
    {
        _settings = settings;
        _registry = registry;
        _installer = installer;
        _notificationManager = new DynamicNotificationManager(keyValueStorage, "Speech.SherpaOnnx");
        _logger = logger;

        IsSupported = IsCurrentRuntimeSupported();
        SupportedLanguages = _registry.Models
            .SelectMany(model => model.SupportedLanguages)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        Descriptor = new SpeechRecognitionEngineDescriptor(
            new DynamicLocaleKey(LocaleKey.SherpaOnnxEngine_Name),
            new DynamicLocaleKey(LocaleKey.SherpaOnnxEngine_Description),
            SpeechRecognitionCapabilities.Offline |
            SpeechRecognitionCapabilities.Streaming |
            SpeechRecognitionCapabilities.ExternalAudioCapture,
            SupportedLanguages);

        if (!IsSupported)
        {
            _notificationManager.Push(
                new DynamicNotificationDescriptor(
                    "unsupported_runtime",
                    new DynamicLocaleKey(LocaleKey.SherpaOnnxEngine_Notification_UnsupportedRuntime),
                    NotificationType.Warning,
                    ForceShow: true));
            return;
        }

        _settings.PropertyChanged += HandleSettingsPropertyChanged;
        _installer.ModelStateChanged += HandleInstallerModelStateChanged;
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSupported) return;

        var metadata = _registry.GetModel(_settings.ModelId);
        var state = await _installer.RefreshStateAsync(metadata.Id, cancellationToken).ConfigureAwait(false);
        RecordPackageState(metadata.Id, state);
        SyncModelNotification(metadata, state);

        var punctState = await _installer.RefreshStateAsync(_registry.PunctuationModel.Id, cancellationToken).ConfigureAwait(false);
        RecordPackageState(_registry.PunctuationModel.Id, punctState);
        if (punctState != SherpaOnnxModelInstallState.Installed && _settings.IsPunctuationEnabled)
        {
            PostToUi(() => _settings.IsPunctuationEnabled = false);
        }
    }

    public async Task<ISpeechRecognitionSession> CreateSessionAsync(
        SpeechRecognitionRequest request,
        CancellationToken cancellationToken = default
    )
    {
        var metadata = _registry.GetModel(_settings.ModelId);
        if (!IsSupported)
        {
            throw new SpeechEngineNotReadyException(
                Id,
                new DynamicLocaleKey(LocaleKey.SherpaOnnxEngine_Name),
                new DynamicLocaleKey(LocaleKey.SherpaOnnxEngine_Notification_UnsupportedRuntime),
                shouldOpenSettings: false);
        }

        if (!string.IsNullOrWhiteSpace(request.Language) &&
            !metadata.SupportedLanguages.Any(l => string.Equals(l, request.Language, StringComparison.OrdinalIgnoreCase)))
        {
            _logger.LogDebug(
                "Requested language {Language} is outside model {ModelId} declared list; continuing with selected model.",
                request.Language,
                metadata.Id);
        }

        var installState = await _installer.RefreshStateAsync(metadata.Id, cancellationToken).ConfigureAwait(false);
        SyncModelNotification(metadata, installState);

        if (installState != SherpaOnnxModelInstallState.Installed)
        {
            throw new SpeechEngineNotReadyException(
                Id,
                new DynamicLocaleKey(LocaleKey.SherpaOnnxEngine_Name),
                new FormattedDynamicLocaleKey(
                    LocaleKey.SherpaOnnxEngine_Notification_ModelNotInstalled,
                    new DirectLocaleKey(metadata.DisplayName)),
                new DynamicLocaleKey(LocaleKey.SherpaOnnxEngine_Notification_OpenSettings),
                shouldOpenSettings: true);
        }

        var modelRoot = _installer.GetInstalledModelPath(metadata);
        var recognizer = CreateRecognizer(metadata, modelRoot, _settings.ThreadCount);
        OfflinePunctuation? punctuation = null;
        try
        {
            if (_settings.IsPunctuationEnabled)
            {
                var punctMetadata = _registry.PunctuationModel;
                var punctState = await _installer.RefreshStateAsync(punctMetadata.Id, cancellationToken).ConfigureAwait(false);
                if (punctState == SherpaOnnxModelInstallState.Installed)
                {
                    try
                    {
                        punctuation = CreatePunctuation(
                            punctMetadata,
                            _installer.GetInstalledPackagePath(punctMetadata),
                            _settings.ThreadCount);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning(
                            ex,
                            "Failed to initialize sherpa-onnx offline punctuation model {PunctuationModelId}; continuing without punctuation.",
                            punctMetadata.Id);
                    }
                }
            }

            return new SherpaOnnxSpeechRecognitionSession(metadata, recognizer, punctuation, _logger);
        }
        catch
        {
            punctuation?.Dispose();
            recognizer.Dispose();
            throw;
        }
    }

    public SettingsItems CreateSettingsItems() => _settings.SettingsItems;

    public void Dispose()
    {
        _settings.PropertyChanged -= HandleSettingsPropertyChanged;
        _installer.ModelStateChanged -= HandleInstallerModelStateChanged;
        _notificationManager.Dispose();
    }

    private void HandleSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SherpaOnnxSettings.ModelId)) return;

        var metadata = _registry.GetModel(_settings.ModelId);
        SyncModelNotification(metadata, _installer.GetModelStatus(metadata.Id).State);
    }

    private void HandleInstallerModelStateChanged(object? sender, string modelId)
    {
        var nextState = _installer.GetModelStatus(modelId).State;
        SherpaOnnxModelInstallState previousState;
        lock (_stateSyncGate)
        {
            previousState = _lastPackageStates.GetValueOrDefault(modelId, SherpaOnnxModelInstallState.NotInstalled);
            _lastPackageStates[modelId] = nextState;
        }

        var isNewlyInstalled = nextState == SherpaOnnxModelInstallState.Installed &&
            previousState is SherpaOnnxModelInstallState.Verifying or SherpaOnnxModelInstallState.Installing;

        if (string.Equals(modelId, _registry.PunctuationModel.Id, StringComparison.OrdinalIgnoreCase))
        {
            if (isNewlyInstalled)
            {
                PostToUi(() => _settings.IsPunctuationEnabled = true);
            }
            else if (nextState == SherpaOnnxModelInstallState.NotInstalled && _settings.IsPunctuationEnabled)
            {
                PostToUi(() => _settings.IsPunctuationEnabled = false);
            }

            return;
        }

        if (isNewlyInstalled)
        {
            PostToUi(() => _settings.ModelId = modelId);
            return;
        }

        var metadata = _registry.GetModel(_settings.ModelId);
        if (!string.Equals(metadata.Id, modelId, StringComparison.OrdinalIgnoreCase)) return;

        PostToUi(() => SyncModelNotification(metadata, nextState));
    }

    private void RecordPackageState(string modelId, SherpaOnnxModelInstallState state)
    {
        lock (_stateSyncGate)
        {
            _lastPackageStates[modelId] = state;
        }
    }

    private static void PostToUi(Action action)
    {
        if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(action);
            return;
        }

        action();
    }

    private void SyncModelNotification(SherpaOnnxModelMetadata metadata, SherpaOnnxModelInstallState state)
    {
        if (state == SherpaOnnxModelInstallState.Installed)
        {
            _notificationManager.Dismiss("model_not_installed");
            return;
        }

        _notificationManager.Push(
            new DynamicNotificationDescriptor(
                "model_not_installed",
                new FormattedDynamicLocaleKey(
                    LocaleKey.SherpaOnnxEngine_Notification_ModelNotInstalled,
                    new DynamicLocaleKey(metadata.DisplayNameKey)),
                ForceShow: true));
    }

    private static OnlineRecognizer CreateRecognizer(SherpaOnnxModelMetadata metadata, string modelRoot, int threadCount)
    {
        var options = metadata.RuntimeOptions;
        var files = metadata.RequiredFiles;

        var config = new OnlineRecognizerConfig
        {
            FeatConfig = new FeatureConfig
            {
                SampleRate = options.SampleRate,
                FeatureDim = options.FeatureDim
            },
            ModelConfig = new OnlineModelConfig
            {
                Transducer = new OnlineTransducerModelConfig
                {
                    Encoder = Path.Combine(modelRoot, files.Encoder),
                    Decoder = Path.Combine(modelRoot, files.Decoder),
                    Joiner = Path.Combine(modelRoot, files.Joiner)
                },
                Tokens = Path.Combine(modelRoot, files.Tokens),
                NumThreads = threadCount <= 0 ? Environment.ProcessorCount : threadCount,
                Provider = options.Provider,
                Debug = 0
            },
            DecodingMethod = options.DecodingMethod,
            MaxActivePaths = options.MaxActivePaths,
            EnableEndpoint = options.EnableEndpoint ? 1 : 0,
            Rule1MinTrailingSilence = options.Rule1MinTrailingSilence,
            Rule2MinTrailingSilence = options.Rule2MinTrailingSilence,
            Rule3MinUtteranceLength = options.Rule3MinUtteranceLength
        };

        return new OnlineRecognizer(config);
    }

    private static OfflinePunctuation CreatePunctuation(
        SherpaOnnxPunctuationModelMetadata metadata,
        string modelRoot,
        int threadCount
    )
    {
        var config = new OfflinePunctuationConfig
        {
            Model = new OfflinePunctuationModelConfig
            {
                CtTransformer = Path.Combine(modelRoot, metadata.ModelFile),
                NumThreads = threadCount <= 0 ? Environment.ProcessorCount : threadCount,
                Provider = "cpu",
                Debug = 0
            }
        };

        return new OfflinePunctuation(config);
    }

    private static bool IsCurrentRuntimeSupported()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return RuntimeInformation.OSArchitecture == Architecture.X64;
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            return RuntimeInformation.OSArchitecture is Architecture.X64 or Architecture.Arm64;
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            return RuntimeInformation.OSArchitecture == Architecture.X64;
        }

        return false;
    }
}
