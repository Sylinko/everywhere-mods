using Avalonia.Threading;
using Everywhere.Modding.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using xionglongztz.ChatTitleBar;

namespace xionglongztz.ChatTitleBarDemo;

public sealed class DemoMod : IMod
{
    public async ValueTask InitializeAsync(IModContext context, CancellationToken cancellationToken)
    {
        var logger = context.Services.GetRequiredService<ILoggerFactory>().CreateLogger(context.ModId);

        // 按钮是 Avalonia 控件（有 UI 线程亲和性），必须在 UI 线程创建与注册。
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            context.Register(ChatWindowTitleBar.Register(new DemoTitleBarButton()));
        });

        logger.LogInformation("Demo title bar button registered (count={Count}, available={Available}).",
            ChatWindowTitleBar.Count,
            ChatWindowTitleBar.IsAvailable);
    }
}