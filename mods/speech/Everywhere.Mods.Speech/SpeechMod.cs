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
using Everywhere.Mods.Speech.Services;
using Everywhere.ViewModels;
using Everywhere.Views.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Everywhere.Mods.Speech;

/// <summary>
/// Entrypoint for the base Speech Recognition mod (<c>everywhere.speech</c>).
/// Provides audio capture, extensible engine contracts, settings UI, and composer integration.
/// Platform entry assemblies subclass this type and override <see cref="CreateBuiltInEngine"/>
/// to supply an OS-native recognition engine without coupling the core assembly to platform TFMs.
/// </summary>
public class SpeechMod : IMod, IAsyncDisposable
{
    private IDisposable? _localeRegistration;
    private MiniAudioContext? _audioContext;
    private MiniAudioDeviceManager? _deviceManager;
    private IAsyncDisposable? _settingsEngine;
    private IAsyncDisposable? _builtInEngineRegistration;
    private ISpeechRecognitionEngine? _builtInEngine;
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

        var storage = context.Services.GetService<IKeyValueStorage>() ?? InMemoryKeyValueStorage.Shared;
        if (CreateBuiltInEngine(context, settings, storage, launcher, loggerFactory) is { } builtInEngine)
        {
            _builtInEngine = builtInEngine;
            _builtInEngineRegistration = SpeechRecognitionRegistry.RegisterEngine(builtInEngine);
        }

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
                try
                {
                    await Dispatcher.UIThread.InvokeAsync((Func<Task>)(() => categoryReg.DisposeAsync().AsTask())).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // UI dispatcher is shutting down during app exit.
                }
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

        if (_builtInEngine is { } builtInEngine)
        {
            _builtInEngine = null;
            switch (builtInEngine)
            {
                case IAsyncDisposable asyncDisposable:
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                    break;
                case IDisposable disposable:
                    disposable.Dispose();
                    break;
            }
        }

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

    /// <summary>
    /// Creates an optional OS-native built-in speech recognition engine for platform entry mods.
    /// </summary>
    protected virtual ISpeechRecognitionEngine? CreateBuiltInEngine(
        IModContext context,
        SpeechSettings settings,
        IKeyValueStorage keyValueStorage,
        ILauncher launcher,
        ILoggerFactory loggerFactory
    ) => null;

    private static void OpenSpeechSettingsCategory() =>
        WeakReferenceMessenger.Default.Send<ApplicationMessage>(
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
