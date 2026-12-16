using Avalonia.Threading;
using Everywhere.Common;
using Everywhere.Configuration;
using Everywhere.Configuration.Engine;
using Everywhere.I18N;
using Everywhere.Modding.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using xionglongztz.ChatTitleBar;

namespace xionglongztz.WindowOpacity;

/// <summary>
/// 窗口透明度模组：在聊天窗口标题栏右上角添加一个三态按钮，用于设置聊天窗口的透明度。
/// </summary>
public sealed class WindowOpacityMod : IMod, IAsyncDisposable
{
    private const string LocaleResourceBaseName = "xionglongztz.WindowOpacity.I18N.Strings";

    private IModContext? _context;
    private ILogger? _logger;
    private SettingsEngine<OpacitySettings>? _settingsEngine;
    private OpacityTitleBarButton? _button;

    /// <inheritdoc />
    public async ValueTask InitializeAsync(IModContext context, CancellationToken cancellationToken)
    {
        _context = context;
        var logger = context.Services.GetRequiredService<ILoggerFactory>().CreateLogger(context.ModId);
        _logger = logger;

        context.Register(
            LocaleManager.RegisterProvider(
                typeof(WindowOpacityMod).Assembly,
                static () => new ResourceManagerLocaleResourceProvider(
                    LocaleResourceBaseName,
                    typeof(WindowOpacityMod).Assembly)));

        var settings = new OpacitySettings();
        _settingsEngine = await context.OpenSettingsAsync(
                settings,
                new SemanticVersion(1),
                OpacitySettingsJsonSerializerContext.Default.Options,
                new OpacitySettingsDescriptors(),
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        // 按钮是 Avalonia 控件（有 UI 线程亲和性），必须在 UI 线程创建、注册并绑定窗口事件。
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var button = new OpacityTitleBarButton(settings);
            _button = button;
            context.Register(ChatWindowTitleBar.Register(button));
        });

        logger.LogInformation(
            "Window opacity button registered (state={State}, opacity={Opacity}%, available={Available}).",
            settings.State,
            settings.OpacityPercent,
            ChatWindowTitleBar.IsAvailable);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        var stopReason = _context?.StopReason;
        try
        {
            if (stopReason == ModStopReason.Exit)
            {
                // 进程退出时 UI 线程可能已经停止：不要触碰 Dispatcher，
                // 也不要把窗口透明度再写回 UI；只丢弃引用并刷盘设置。
            }
            else
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    _button?.DetachFromWindow();
                });
            }
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "Failed to detach the window opacity button cleanly.");
        }
        finally
        {
            _button = null;
            try
            {
                if (_settingsEngine is not null)
                {
                    await _settingsEngine.DisposeAsync().ConfigureAwait(false);
                }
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