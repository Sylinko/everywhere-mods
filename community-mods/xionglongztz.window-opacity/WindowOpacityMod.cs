using Avalonia.Threading;
using Everywhere.Common;
using Everywhere.Configuration;
using Everywhere.Configuration.Engine;
using Everywhere.I18N;
using Everywhere.Modding.Abstractions;
using Everywhere.Mods.Api;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace xionglongztz.WindowOpacity;

/// <summary>
/// 窗口透明度模组：通过 everywhere.api 的标题栏扩展区（titlebar.extensions）向聊天窗口标题栏添加一个三态按钮，
/// 用于设置聊天窗口的透明度（关闭 / 失焦时变暗 / 始终透明，滚轮调整 50%–100%）。
/// </summary>
public sealed class WindowOpacityMod : IMod, IAsyncDisposable
{
    private const string LocaleResourceBaseName = "xionglongztz.WindowOpacity.I18N.Strings";

    private IModContext? _context;
    private ILogger? _logger;
    private SettingsEngine<OpacitySettings>? _settingsEngine;
    private OpacityController? _controller;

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

        // 防御性归一化：例如用户手工编辑 settings.json 写入了越界值。
        settings.Normalize();

        // 控件与窗口都是 Avalonia UI 线程亲和的：必须在 UI 线程创建控制器、接管窗口并向 everywhere.api 注册贡献。
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!EverywhereApi.TryGetChat(out var chat))
            {
                logger.LogWarning("everywhere.api is not active; the window opacity title bar button will not be added.");
                return;
            }

            var controller = new OpacityController(settings);
            _controller = controller;

            var extension = new OpacityTitleBarExtension(settings, controller);

            if (chat.Window.ActiveWindow is { } window)
            {
                controller.Attach(window);
            }

            // 贡献句柄交给 IModContext.Register：禁用 / 热卸载模组时由 everywhere.api 移除按钮并回收所有委托。
            context.Register(chat.UI.Contribute(
                ChatSlotIds.TitleBarExtensions,
                extension.Contribution));

            logger.LogInformation(
                "Window opacity title bar extension registered (state={State}, opacity={Opacity}%, windowAttached={WindowAttached}).",
                settings.State,
                settings.OpacityPercent,
                chat.Window.ActiveWindow is not null);
        });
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
            else if (_controller is { } controller)
            {
                // 解除对聊天窗口的接管：恢复 100% 不透明并还原宿主的透明级别（丙烯酸模糊）。
                // 传给 IModContext.Register 的贡献句柄随后由撤销队列释放（移除标题栏按钮）。
                await Dispatcher.UIThread.InvokeAsync(() => controller.Dispose());
            }
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "Failed to restore the chat window opacity cleanly.");
        }
        finally
        {
            _controller = null;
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