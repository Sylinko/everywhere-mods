using Avalonia.Threading;
using Everywhere.Chat;
using Everywhere.Chat.Plugins;
using Everywhere.Common;
using Everywhere.Configuration;
using Everywhere.Configuration.Engine;
using Everywhere.I18N;
using Everywhere.Interop;
using Everywhere.Modding.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace xionglongztz.ToastNotification;

/// <summary>
/// 系统通知（Toast）模组的入口。
/// <list type="bullet">
/// <item>注册公共通知接口 <see cref="ToastNotificationApi"/>（供其它模组调用）；</item>
/// <item>注册 <c>send_notification</c> AI 工具；</item>
/// <item>在聊天窗口不位于前台时，为“回答完成 / 需要审批操作 / 需要回答提问”弹出系统通知。</item>
/// </list>
/// </summary>
public sealed class ToastNotificationMod : IMod, IAsyncDisposable
{
    private const string LocaleResourceBaseName = "xionglongztz.ToastNotification.I18N.Strings";

    private IModContext? _context;
    private ILogger? _logger;
    private SettingsEngine<ToastNotificationSettings>? _settingsEngine;
    private IAsyncDisposable? _settingsRegistration;
    private IAsyncDisposable? _pluginRegistration;
    private ToastNotificationService? _toastService;
    private EverywhereFocusWatcher? _focusWatcher;
    private ChatNotificationMonitor? _monitor;
    private ToastNotificationChatPlugin? _plugin;

    /// <inheritdoc />
    public async ValueTask InitializeAsync(IModContext context, CancellationToken cancellationToken)
    {
        _context = context;
        var logger = context.Services.GetRequiredService<ILoggerFactory>().CreateLogger(context.ModId);
        _logger = logger;

        context.Register(
            LocaleManager.RegisterProvider(
                typeof(ToastNotificationMod).Assembly,
                static () => new ResourceManagerLocaleResourceProvider(
                    LocaleResourceBaseName,
                    typeof(ToastNotificationMod).Assembly)));

        var settings = new ToastNotificationSettings();
        _settingsEngine = await context.OpenSettingsAsync(
                settings,
                new SemanticVersion(1),
                ToastNotificationSettingsJsonSerializerContext.Default.Options,
                new ToastNotificationSettingsDescriptors(),
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (context.Services.GetService<IModSettingsRegistry>() is { } settingsRegistry)
        {
            _settingsRegistration = settingsRegistry.Register(context, () => settings.SettingsItems);
        }

        var toastService = new ToastNotificationService(
            context.InstallationDirectory,
            context.DataDirectory,
            context.Services.GetService<INativeHelper>(),
            logger);
        _toastService = toastService;
        ToastNotificationApi.Attach(toastService);

        _plugin = new ToastNotificationChatPlugin(toastService, logger);
        _pluginRegistration = context.Services.GetRequiredService<IChatPluginManager>().RegisterChatPlugin(_plugin);
        context.Register(_pluginRegistration);

        if (context.Services.GetService<IChatContextManager>() is { } contextManager)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                var watcher = new EverywhereFocusWatcher(logger);
                watcher.Attach();
                _focusWatcher = watcher;

                var monitor = new ChatNotificationMonitor(contextManager, watcher, toastService, settings, logger);
                monitor.Start();
                _monitor = monitor;
            });
        }
        else
        {
            logger.LogDebug(
                "IChatContextManager is not available in this host; background chat notifications are disabled.");
        }

        logger.LogInformation("Toast notification mod initialized (backend available: {Available}).", toastService.IsAvailable);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var stopReason = _context?.StopReason;
        var logger = _logger;

        try
        {
            // 1. Stop chat observers first so no new notifications are produced while tearing down.
            if (stopReason == ModStopReason.Exit)
            {
                // Process exit: never touch the UI dispatcher; unsubscribing events is safe and dispatcher-free.
                _monitor?.Dispose();
                _focusWatcher?.Dispose();
            }
            else
            {
                try
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        _monitor?.Dispose();
                        _focusWatcher?.Dispose();
                    });
                }
                catch (Exception exception)
                {
                    logger?.LogWarning(exception, "Failed to stop chat observers on the UI thread cleanly.");
                    _monitor?.Dispose();
                    _focusWatcher?.Dispose();
                }
            }

            _monitor = null;
            _focusWatcher = null;

            // 2. Remove the AI tool.
            if (_pluginRegistration is { } pluginRegistration)
            {
                _pluginRegistration = null;
                if (stopReason == ModStopReason.Exit)
                {
                    await pluginRegistration.DisposeAsync().ConfigureAwait(false);
                }
                else
                {
                    await Dispatcher.UIThread.InvokeAsync(async () => await pluginRegistration.DisposeAsync());
                }
            }

            _plugin?.Dispose();
            _plugin = null;

            // 3. Detach the settings UI.
            if (_settingsRegistration is { } settingsRegistration)
            {
                _settingsRegistration = null;
                await settingsRegistration.DisposeAsync().ConfigureAwait(false);
            }

            // 4. Invalidate the public API and withdraw all active notifications.
            if (_toastService is { } toastService)
            {
                _toastService = null;
                ToastNotificationApi.Detach(toastService);
                toastService.Dispose();
            }
        }
        finally
        {
            _monitor = null;
            _focusWatcher = null;
            _plugin = null;
            _pluginRegistration = null;
            _settingsRegistration = null;
            _toastService = null;

            try
            {
                if (_settingsEngine is not null)
                {
                    await _settingsEngine.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (Exception exception)
            {
                logger?.LogWarning(exception, "Failed to flush toast notification mod settings.");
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