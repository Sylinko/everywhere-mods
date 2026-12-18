using Microsoft.Extensions.Logging;
using Everywhere.Interop;

namespace xionglongztz.ToastNotification.Internal;

/// <summary>
/// 已经归一化、准备交给具体后端的通知展示数据。
/// </summary>
internal sealed record ToastPresentation(
    string Id,
    string Tag,
    string? Title,
    string Message,
    IReadOnlyList<ToastAction> Actions,
    string? IconFilePath,
    bool IsSilent,
    ToastDuration Duration,
    DateTimeOffset? ExpirationTime
);

/// <summary>
/// 平台相关的通知后端。
/// </summary>
internal interface IToastBackend : IDisposable
{
    bool IsAvailable { get; }

    /// <summary>
    /// 显示一条通知。回调恰好被调用一次。
    /// </summary>
    void Show(ToastPresentation presentation, Action<ToastResult> onCompleted);

    /// <summary>
    /// 从屏幕上/操作中心里撤销指定标签的通知（如果仍然存在）。
    /// </summary>
    void Remove(string tag);
}

internal static class ToastBackendFactory
{
    public static IToastBackend Create(INativeHelper? nativeHelper, ILogger logger)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                return CreateWindowsBackend(logger);
            }
            catch (Exception exception)
            {
                logger.LogWarning(
                    exception,
                    "WinRT toast backend is unavailable; falling back to the host desktop notification helper.");
            }
        }

        if (nativeHelper is not null)
        {
            return new FallbackToastBackend(nativeHelper, logger);
        }

        return new UnavailableToastBackend();
    }

    // Kept out of line so the WinRT projections are only loaded on Windows.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static IToastBackend CreateWindowsBackend(ILogger logger) => new WindowsToastBackend(logger);
}

/// <summary>
/// 非 Windows 平台（或 WinRT 不可用）时的降级实现：使用宿主提供的桌面通知。
/// 不支持自定义图标与操作按钮；返回 true（被点击）时按“激活”处理。
/// </summary>
internal sealed class FallbackToastBackend(INativeHelper nativeHelper, ILogger logger) : IToastBackend
{
    public bool IsAvailable => true;

    public void Show(ToastPresentation presentation, Action<ToastResult> onCompleted)
    {
        var title = presentation.Title;
        var message = presentation.Message;
        _ = Task.Run(async () =>
        {
            ToastResult result;
            try
            {
                var activated = await nativeHelper.ShowDesktopNotificationAsync(message, title).ConfigureAwait(false);
                result = new ToastResult(activated ? ToastResultKind.Activated : ToastResultKind.Dismissed);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Fallback desktop notification failed.");
                result = new ToastResult(ToastResultKind.Failed);
            }

            try
            {
                onCompleted(result);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Toast completion callback threw.");
            }
        });
    }

    public void Remove(string tag)
    {
        // The host helper does not expose a way to withdraw a notification.
    }

    public void Dispose()
    {
    }
}

internal sealed class UnavailableToastBackend : IToastBackend
{
    public bool IsAvailable => false;

    public void Show(ToastPresentation presentation, Action<ToastResult> onCompleted) =>
        onCompleted(new ToastResult(ToastResultKind.Unavailable));

    public void Remove(string tag)
    {
    }

    public void Dispose()
    {
    }
}

internal sealed class NullDisposable : IDisposable
{
    public static NullDisposable Instance { get; } = new();

    private NullDisposable()
    {
    }

    public void Dispose()
    {
    }
}