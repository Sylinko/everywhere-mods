using Avalonia;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using Everywhere.Common;
using Everywhere.Configuration;
using Everywhere.I18N;
using Everywhere.Interop;
using Everywhere.Messages;
using Everywhere.Modding.Abstractions;
using Everywhere.Mods.Speech.Abstractions;
using Everywhere.Mods.Speech.Audio;
using Everywhere.Mods.Speech.Configuration;
#if WINDOWS
using Everywhere.Mods.Speech.Engines.WinRT;
#elif MACOS
using Everywhere.Mods.Speech.Engines.Apple;
#endif
using Everywhere.Mods.Speech.Services;
using Everywhere.ViewModels;
using Everywhere.Views.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Everywhere.Mods.Speech;

/// <summary>
/// Entrypoint for the base Speech Recognition mod (<c>everywhere.speech</c>).
/// Provides audio capture, OS native engines, extensible engine contracts, settings UI, and composer integration.
/// </summary>
public sealed class SpeechMod : IMod, IAsyncDisposable
{
    private IDisposable? _localeRegistration;
    private MiniAudioContext? _audioContext;
    private MiniAudioDeviceManager? _deviceManager;
    private IAsyncDisposable? _settingsEngine;
    private IAsyncDisposable? _builtInEngineRegistration;
    private IDisposable? _builtInEngineDisposable;
    private SpeechRecognitionService? _service;
    private ChatInputSpeechConnector? _connector;
    private SpeechSettings? _settings;
    private SpeechSettingsCategory? _settingsCategory;
    private IAsyncDisposable? _categoryRegistration;
    private IAsyncDisposable? _modSettingsRegistration;

    /// <inheritdoc />
    public async ValueTask InitializeAsync(IModContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        _localeRegistration = LocaleManager.RegisterProvider(
            typeof(SpeechMod).Assembly,
            static () => new ResourceManagerLocaleResourceProvider(
                "Everywhere.Mods.Speech.I18N.Strings",
                typeof(SpeechMod).Assembly));

        var loggerFactory = context.Services.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance;

        _audioContext = new MiniAudioContext(loggerFactory.CreateLogger<MiniAudioContext>());
        _deviceManager = new MiniAudioDeviceManager(_audioContext, loggerFactory);
        SpeechRecognitionRegistry.AudioDevices = _deviceManager;

        var launcher = context.Services.GetService<ILauncher>() ?? BetterBclLauncher.Shared;
        var settings = new SpeechSettings();
        settings.AttachLauncher(launcher);
        _settings = settings;
        _settingsEngine = await context.OpenSettingsAsync(
                settings,
                new SemanticVersion(1),
                SpeechSettingsJsonSerializerContext.Default.Options,
                new SpeechSettingsDescriptors(),
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        RegisterBuiltInEngine(context, settings, launcher, loggerFactory);

        _service = new SpeechRecognitionService(
            settings,
            _deviceManager,
            loggerFactory.CreateLogger<SpeechRecognitionService>());

        _connector = new ChatInputSpeechConnector(
            _service,
            settings,
            loggerFactory.CreateLogger<ChatInputSpeechConnector>());

        if (Application.Current is not null)
        {
            (_settingsCategory, _categoryRegistration) = await Dispatcher.UIThread.InvokeAsync<(SpeechSettingsCategory?, IAsyncDisposable?)>(() =>
            {
                var mainViewModel = context.Services.GetService<MainViewModel>();
                if (mainViewModel is null) return (null, null);

                var category = new SpeechSettingsCategory(settings);
                return (category, mainViewModel.RegisterSettingsCategory(category));
            });
        }
        else if (context.Services.GetService<MainViewModel>() is { } mainViewModel)
        {
            _settingsCategory = new SpeechSettingsCategory(settings);
            _categoryRegistration = mainViewModel.RegisterSettingsCategory(_settingsCategory);
        }

        if (context.Services.GetService<IModSettingsRegistry>() is { } modSettingsRegistry)
        {
            var card = new SpeechModSettingsCard(OpenSpeechSettingsCategory);
            _modSettingsRegistration = modSettingsRegistry.Register(context, () => card.SettingsItems);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_connector is { } connector)
        {
            _connector = null;
            await connector.DisposeAsync().ConfigureAwait(false);
        }

        if (_modSettingsRegistration is { } modSettingsReg)
        {
            _modSettingsRegistration = null;
            await modSettingsReg.DisposeAsync().ConfigureAwait(false);
        }

        if (_settingsCategory is { } settingsCategory)
        {
            _settingsCategory = null;
            settingsCategory.Dispose();
        }

        if (_categoryRegistration is { } categoryReg)
        {
            _categoryRegistration = null;
            if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
            {
                await Dispatcher.UIThread.InvokeAsync((Func<Task>)(() => categoryReg.DisposeAsync().AsTask())).ConfigureAwait(false);
            }
            else
            {
                await categoryReg.DisposeAsync().ConfigureAwait(false);
            }
        }

        if (_service is { } service)
        {
            _service = null;
            await service.DisposeAsync().ConfigureAwait(false);
        }

        if (_builtInEngineRegistration is { } engineReg)
        {
            _builtInEngineRegistration = null;
            await engineReg.DisposeAsync().ConfigureAwait(false);
        }

        _builtInEngineDisposable?.Dispose();
        _builtInEngineDisposable = null;

        SpeechRecognitionRegistry.AudioDevices = null;
        _deviceManager = null;

        _audioContext?.Dispose();
        _audioContext = null;

        _settings?.DetachLauncher();
        _settings = null;

        if (_settingsEngine is { } settingsEngine)
        {
            _settingsEngine = null;
            await settingsEngine.DisposeAsync().ConfigureAwait(false);
        }

        _localeRegistration?.Dispose();
        _localeRegistration = null;

        SpeechRecognitionRegistry.ClearForUnload();
    }

    private void RegisterBuiltInEngine(
        IModContext context,
        SpeechSettings settings,
        ILauncher launcher,
        ILoggerFactory loggerFactory
    )
    {
#if WINDOWS
        var storage = context.Services.GetService<IKeyValueStorage>() ?? InMemoryKeyValueStorage.Shared;
        var engine = new WinRTSpeechRecognitionEngine(
            settings,
            storage,
            launcher,
            loggerFactory.CreateLogger<WinRTSpeechRecognitionEngine>());
        _builtInEngineDisposable = engine;
        _builtInEngineRegistration = SpeechRecognitionRegistry.RegisterEngine(engine);
#elif MACOS
        var storage = context.Services.GetService<IKeyValueStorage>() ?? InMemoryKeyValueStorage.Shared;
        var engine = new AppleSpeechRecognitionEngine(
            settings,
            storage,
            loggerFactory.CreateLogger<AppleSpeechRecognitionEngine>());
        _builtInEngineDisposable = engine;
        _builtInEngineRegistration = SpeechRecognitionRegistry.RegisterEngine(engine);
#endif
    }

    private static void OpenSpeechSettingsCategory() =>
        WeakReferenceMessenger.Default.Send(
            new ShowWindowMessage(
                ShowWindowMessage.MainWindow,
                $"{nameof(SettingsPage)}/{SpeechSettingsCategory.CategoryRouteKey}"));

    private sealed class InMemoryKeyValueStorage : IKeyValueStorage
    {
        public static readonly InMemoryKeyValueStorage Shared = new();

        public T? Get<T>(string key, T? defaultValue = default) => defaultValue;

        public void Set<T>(string key, T? value) { }

        public bool Contains(string key) => false;

        public void Remove(string key) { }
    }
}
