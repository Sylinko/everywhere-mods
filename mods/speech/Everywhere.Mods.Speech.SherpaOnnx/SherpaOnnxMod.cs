using Avalonia.Platform.Storage;
using Everywhere.Common;
using Everywhere.Configuration;
using Everywhere.I18N;
using Everywhere.Modding.Abstractions;
using Everywhere.Mods.Speech.Abstractions;
using Everywhere.Mods.Speech.SherpaOnnx.Configuration;
using Everywhere.Mods.Speech.SherpaOnnx.Engine;
using Everywhere.Mods.Speech.SherpaOnnx.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Everywhere.Mods.Speech.SherpaOnnx;

/// <summary>
/// Entrypoint for the Sherpa-ONNX offline speech engine mod (<c>everywhere.speech.sherpa-onnx</c>).
/// Registers its streaming Zipformer engine and nested settings into the base <c>everywhere.speech</c> registry.
/// </summary>
public sealed class SherpaOnnxMod : IMod, IAsyncDisposable
{
    private IDisposable? _localeRegistration;
    private IAsyncDisposable? _settingsEngine;
    private SherpaOnnxModelInstaller? _installer;
    private SherpaOnnxSettings? _settings;
    private IAsyncDisposable? _engineRegistration;
    private SherpaOnnxSpeechRecognitionEngine? _engine;

    /// <inheritdoc />
    public async ValueTask InitializeAsync(IModContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        _localeRegistration = LocaleManager.RegisterProvider(
            typeof(SherpaOnnxMod).Assembly,
            static () => new ResourceManagerLocaleResourceProvider(
                "Everywhere.Mods.Speech.SherpaOnnx.I18N.Strings",
                typeof(SherpaOnnxMod).Assembly));

        var loggerFactory = context.Services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;
        var downloadService = context.Services.GetService<IFileDownloadService>();
        var keyValueStorage = context.Services.GetService<IKeyValueStorage>() ?? InMemoryKeyValueStorage.Shared;
        var launcher = context.Services.GetService<ILauncher>();

        var registry = new SherpaOnnxModelRegistry();
        _installer = new SherpaOnnxModelInstaller(
            context.DataDirectory,
            registry,
            downloadService,
            loggerFactory.CreateLogger<SherpaOnnxModelInstaller>());

        _settings = new SherpaOnnxSettings();
        _settings.AttachServices(registry, _installer, launcher);

        _settingsEngine = await context.OpenSettingsAsync(
                _settings,
                new SemanticVersion(1),
                SherpaOnnxSettingsJsonSerializerContext.Default.Options,
                new SherpaOnnxSettingsDescriptors(),
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        _engine = new SherpaOnnxSpeechRecognitionEngine(
            _settings,
            registry,
            _installer,
            keyValueStorage,
            loggerFactory.CreateLogger<SherpaOnnxSpeechRecognitionEngine>());

        _engineRegistration = SpeechRecognitionRegistry.RegisterEngine(_engine);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_engineRegistration is { } engineReg)
        {
            _engineRegistration = null;
            await engineReg.DisposeAsync().ConfigureAwait(false);
        }

        _engine?.Dispose();
        _engine = null;

        _installer?.Dispose();
        _installer = null;

        _settings?.DetachServices();
        _settings = null;

        if (_settingsEngine is { } settingsEngine)
        {
            _settingsEngine = null;
            await settingsEngine.DisposeAsync().ConfigureAwait(false);
        }

        _localeRegistration?.Dispose();
        _localeRegistration = null;
    }

    private sealed class InMemoryKeyValueStorage : IKeyValueStorage
    {
        public static readonly InMemoryKeyValueStorage Shared = new();

        public T? Get<T>(string key, T? defaultValue = default) => defaultValue;

        public void Set<T>(string key, T? value) { }

        public bool Contains(string key) => false;

        public void Remove(string key) { }
    }
}
