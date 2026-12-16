using Avalonia.Threading;
using Everywhere.Modding.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace xionglongztz.ChatTitleBar;

/// <summary>
/// 聊天标题栏按钮扩展 API 模组：把扩展按钮容器挂到聊天窗口标题栏，
/// 并在卸载时完整还原，供其它模组通过 <see cref="ChatWindowTitleBar"/> 注册按钮。
/// </summary>
public sealed class ChatTitleBarApiMod : IMod, IAsyncDisposable
{
    private IModContext? _context;
    private ILogger? _logger;

    /// <inheritdoc />
    public async ValueTask InitializeAsync(IModContext context, CancellationToken cancellationToken)
    {
        _context = context;
        var logger = context.Services.GetRequiredService<ILoggerFactory>().CreateLogger(context.ModId);
        _logger = logger;

        // 不要通过 context.Services 解析宿主的 ChatWindow 单例：在模组的激活作用域里解析宿主单例，
        // 会让它关联到本模组的可收集 AssemblyLoadContext，导致热卸载时无法回收。
        // ChatWindowTitleBar.Attach 改为从 Avalonia 桌面生命周期的窗口列表里按类型查找聊天窗口。
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ChatWindowTitleBar.Attach(logger))
            {
                logger.LogError(
                    "Chat title bar buttons cannot be shown because the chat window could not be located. " +
                    "This mod may be incompatible with the current Everywhere version.");
            }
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
                // 进程退出时 UI 线程可能已经停止，不能触碰 Dispatcher。
                ChatWindowTitleBar.DetachWithoutUi();
            }
            else
            {
                await Dispatcher.UIThread.InvokeAsync(ChatWindowTitleBar.Detach);
            }
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "Failed to detach chat title bar buttons cleanly.");
            ChatWindowTitleBar.DetachWithoutUi();
        }
        finally
        {
            _context = null;
            _logger = null;
        }
    }
}