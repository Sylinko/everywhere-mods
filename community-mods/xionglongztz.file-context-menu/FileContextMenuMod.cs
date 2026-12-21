using Avalonia;
using Avalonia.Threading;
using Everywhere;
using Everywhere.Common;
using Everywhere.Configuration;
using Everywhere.Configuration.Engine;
using Everywhere.I18N;
using Everywhere.Modding.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ShadUI;
using xionglongztz.FileContextMenu.I18N;

namespace xionglongztz.FileContextMenu;

/// <summary>
/// Entry point of the “Ask Everywhere” file menu mod.
/// <list type="bullet">
/// <item>Adds a switch to Settings → General (next to Software Update / Automatic Update / Launch at Startup).</item>
/// <item>Registers <c>HKEY_CLASSES_ROOT\*\shell\Everywhere</c> (“问问 Everywhere”) when the switch is on.</item>
/// <item>Handles <c>sylinko-everywhere://ask-everywhere?path=&lt;file&gt;</c> callbacks and file paths passed on
/// the command line, attaching the file to a new chat in the chat window.</item>
/// </list>
/// </summary>
public sealed class FileContextMenuMod : IMod, IAsyncDisposable
{
    private const string LocaleResourceBaseName = "xionglongztz.FileContextMenu.I18N.Strings";

    private IModContext? _context;
    private ILogger? _logger;
    private SettingsEngine<FileContextMenuSettings>? _settingsEngine;
    private FileContextMenuSettings? _settingsModel;
    private FileContextMenuRegistry? _registry;
    private GeneralSettingsContributor? _contributor;
    private FileActivationService? _activationService;
    private UrlProtocolHandlerRegistration? _protocolRegistration;
    private App? _hookedApp;
    private EventHandler? _appReadyHandler;
    private CancellationTokenSource? _toggleCancellation;
    private Task? _toggleTask;
    private Task? _startupStateTask;

    /// <inheritdoc />
    public async ValueTask InitializeAsync(IModContext context, CancellationToken cancellationToken)
    {
        _context = context;
        var logger = context.Services.GetRequiredService<ILoggerFactory>().CreateLogger(context.ModId);
        _logger = logger;

        context.Register(
            LocaleManager.RegisterProvider(
                typeof(FileContextMenuMod).Assembly,
                static () => new ResourceManagerLocaleResourceProvider(
                    LocaleResourceBaseName,
                    typeof(FileContextMenuMod).Assembly)));

        var settings = new FileContextMenuSettings();
        _settingsModel = settings;
        _settingsEngine = await context.OpenSettingsAsync(
                settings,
                new SemanticVersion(1),
                FileContextMenuSettingsJsonSerializerContext.Default.Options,
                new FileContextMenuSettingsDescriptors(),
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var executablePath = ResolveExecutablePath();
        var registry = new FileContextMenuRegistry(executablePath, context.DataDirectory, logger);
        _registry = registry;

        var activationService = new FileActivationService(context.Services, logger);
        _activationService = activationService;

        // Register the URL protocol handler first: its availability decides the registry command form.
        var protocolHandler = new FileOpenProtocolHandler(activationService, logger);
        _protocolRegistration = UrlProtocolHandlerRegistration.TryRegister(context.Services, protocolHandler, logger);
        registry.UseUrlProtocol = _protocolRegistration is not null;

        // Settings → General: add the switch to the same row as Software Update / Automatic Update / Startup.
        await Dispatcher.UIThread.InvokeAsync(
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var contributor = new GeneralSettingsContributor(
                    context.Services.GetRequiredService<Settings>(),
                    () => registry.IsInstalled,
                    OnToggleRequested);
                contributor.Attach();
                _contributor = contributor;
            }).GetTask().ConfigureAwait(false);

        // Apply the persisted intent (default: enabled) without blocking startup.
        _startupStateTask = ApplyPersistedStateAsync(registry, settings, context.Stopping);

        // Files passed as plain command-line arguments (e.g. `Everywhere.exe "C:\Report.pdf"`).
        HookStartupFileArguments(activationService, context.Stopping);

        logger.LogInformation(
            "Initialized (executable: {ExecutablePath}, url protocol: {UseUrlProtocol}, registration: {Scope}).",
            executablePath,
            registry.UseUrlProtocol,
            registry.InstalledScope);
    }

    private static string ResolveExecutablePath()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath))
        {
            return Path.GetFullPath(processPath);
        }

        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Everywhere.exe"));
    }

    private void OnToggleRequested(bool enabled)
    {
        var context = _context;
        var registry = _registry;
        var contributor = _contributor;
        var settings = _settingsModel;
        var logger = _logger;
        if (context is null || registry is null || contributor is null || settings is null || logger is null) return;

        _toggleCancellation?.Cancel();
        _toggleCancellation?.Dispose();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(context.Stopping);
        _toggleCancellation = cancellation;
        _toggleTask = ApplyToggleAsync(enabled, registry, contributor, settings, logger, cancellation.Token);
    }

    private static async Task ApplyToggleAsync(
        bool enabled,
        FileContextMenuRegistry registry,
        GeneralSettingsContributor contributor,
        FileContextMenuSettings settings,
        ILogger logger,
        CancellationToken cancellationToken
    )
    {
        // Disable the switch while the (possibly elevated) registry update runs.
        await Dispatcher.UIThread.InvokeAsync(() => contributor.SetInteractionEnabled(false)).GetTask().ConfigureAwait(false);

        ContextMenuUpdateResult result;
        try
        {
            result = await Task.Run(() => enabled ? registry.Enable() : registry.Disable(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Updating the file context menu failed.");
            result = ContextMenuUpdateResult.Failed;
        }

        var succeeded = result != ContextMenuUpdateResult.Failed;
        var actualInstalled = registry.IsInstalled;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (cancellationToken.IsCancellationRequested) return;

            if (succeeded) settings.IsFileContextMenuEnabled = enabled;
            contributor.SetValueFromActual(actualInstalled);
            contributor.SetInteractionEnabled(true);
            ShowToggleToast(enabled, result, logger);
        }).GetTask().ConfigureAwait(false);
    }

    private static void ShowToggleToast(bool enabled, ContextMenuUpdateResult result, ILogger logger)
    {
        if (result == ContextMenuUpdateResult.Failed)
        {
            ToastManager.Error(
                LocaleKey.FileContextMenu_Toast_Failed_Title.I18N(),
                LocaleKey.FileContextMenu_Toast_Failed_Content.I18N());
            return;
        }

        if (!enabled)
        {
            ToastManager.Success(LocaleKey.FileContextMenu_Toast_Disabled_Title.I18N());
            return;
        }

        logger.LogInformation("File context menu enabled: {Result}.", result);
        ToastManager.Success(
            LocaleKey.FileContextMenu_Toast_Enabled_Title.I18N(),
            result == ContextMenuUpdateResult.InstalledAllUsers
                ? LocaleKey.FileContextMenu_Toast_Enabled_Machine.I18N()
                : LocaleKey.FileContextMenu_Toast_Enabled_User.I18N());
    }

    private async Task ApplyPersistedStateAsync(
        FileContextMenuRegistry registry,
        FileContextMenuSettings settings,
        CancellationToken stoppingToken
    )
    {
        var logger = _logger;
        try
        {
            var desired = settings.IsFileContextMenuEnabled;
            var requiresChange = desired ? !registry.IsUpToDate : registry.IsInstalled;
            if (requiresChange)
            {
                var result = await Task.Run(() => desired ? registry.Enable() : registry.Disable(), stoppingToken).ConfigureAwait(false);
                logger?.LogInformation("Applied persisted file context menu setting (desired: {Desired}) → {Result}.", desired, result);
            }

            var actualInstalled = registry.IsInstalled;
            if (_contributor is { } contributor)
            {
                await Dispatcher.UIThread.InvokeAsync(
                        () => contributor.SetValueFromActual(actualInstalled),
                        DispatcherPriority.Background,
                        stoppingToken)
                    .GetTask()
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to apply the persisted file context menu setting.");
        }
    }

    private void HookStartupFileArguments(FileActivationService activationService, CancellationToken stoppingToken)
    {
        var logger = _logger;
        IReadOnlyList<string> filePaths;
        try
        {
            filePaths = CommandLineFileResolver.Resolve(Environment.GetCommandLineArgs());
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "Failed to inspect the command-line arguments.");
            return;
        }

        if (filePaths.Count == 0) return;

        if (Application.Current is not App app)
        {
            logger?.LogDebug("Command-line file activation is unavailable outside the Everywhere desktop application.");
            return;
        }

        void Open()
        {
            if (stoppingToken.IsCancellationRequested) return;
            _ = OpenStartupFilesAsync(activationService, filePaths, stoppingToken);
        }

        if (app.IsReady)
        {
            // Hot-loaded mod in an already running application.
            Dispatcher.UIThread.Post(Open, DispatcherPriority.Background);
            return;
        }

        EventHandler handler = null!;
        handler = (_, _) =>
        {
            app.Ready -= handler;
            if (ReferenceEquals(_hookedApp, app))
            {
                _hookedApp = null;
                _appReadyHandler = null;
            }

            Open();
        };
        _hookedApp = app;
        _appReadyHandler = handler;
        app.Ready += handler;
    }

    private async Task OpenStartupFilesAsync(
        FileActivationService activationService,
        IReadOnlyList<string> filePaths,
        CancellationToken stoppingToken
    )
    {
        try
        {
            _logger?.LogInformation("Opening {Count} file(s) passed on the command line in a new chat.", filePaths.Count);
            if (!await activationService.OpenFilesAsync(filePaths, stoppingToken).ConfigureAwait(false))
            {
                _logger?.LogWarning("None of the command-line files could be attached to a new chat.");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Failed to open the command-line files in a new chat.");
        }
    }

    private void UnhookAppReady()
    {
        if (_hookedApp is { } app && _appReadyHandler is { } handler)
        {
            app.Ready -= handler;
        }

        _hookedApp = null;
        _appReadyHandler = null;
    }

    private async Task AwaitSafelyAsync(Task? task, ILogger? logger)
    {
        if (task is null) return;
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger?.LogDebug(ex, "A background file context menu task ended with an error during teardown.");
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var context = _context;
        var logger = _logger;
        var stopReason = context?.StopReason;

        try
        {
            // 1. Stop receiving protocol callbacks and readiness notifications.
            _protocolRegistration?.Dispose();
            _protocolRegistration = null;
            UnhookAppReady();

            // 2. Stop and drain in-flight work before tearing down UI/settings.
            try
            {
                _toggleCancellation?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            await AwaitSafelyAsync(_toggleTask, logger).ConfigureAwait(false);
            await AwaitSafelyAsync(_startupStateTask, logger).ConfigureAwait(false);
            _toggleTask = null;
            _startupStateTask = null;
            _toggleCancellation?.Dispose();
            _toggleCancellation = null;

            // 3. Remove the settings switch.
            if (_contributor is { } contributor)
            {
                if (stopReason == ModStopReason.Exit)
                {
                    // Never touch the dispatcher during process exit; the visual tree is going away.
                    contributor.DetachWithoutDispatcher();
                }
                else
                {
                    try
                    {
                        await Dispatcher.UIThread.InvokeAsync(contributor.Detach).GetTask().ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        logger?.LogWarning(ex, "Failed to detach the settings switch on the UI thread.");
                        contributor.DetachWithoutDispatcher();
                    }
                }
            }

            _contributor = null;

            // 4. Hot unload only: silently remove a per-user registration so a disabled/uninstalled mod
            //    does not leave a dead menu entry. Machine-wide entries are kept to avoid repeated UAC prompts
            //    during hot reload; turning the switch off removes them.
            if (stopReason != ModStopReason.Exit && _registry is { } registry)
            {
                try
                {
                    await Task.Run(registry.RemoveCurrentUserEntryAndNotify).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger?.LogDebug(ex, "Failed to remove the per-user file context menu entry during unload.");
                }
            }
        }
        finally
        {
            _contributor = null;
            _activationService = null;
            _registry = null;
            _settingsModel = null;
            _protocolRegistration = null;
            _hookedApp = null;
            _appReadyHandler = null;

            try
            {
                if (_settingsEngine is not null)
                {
                    await _settingsEngine.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Failed to flush the file context menu settings.");
            }
            finally
            {
                _settingsEngine = null;
                _context = null;
                _logger = null;
            }
        }
    }
}