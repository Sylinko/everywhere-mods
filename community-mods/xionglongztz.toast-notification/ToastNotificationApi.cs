using xionglongztz.ToastNotification.Internal;

namespace xionglongztz.ToastNotification;

/// <summary>
/// 面向其它模组的公共通知接口。其它模组声明依赖
/// <c>xionglongztz.toast-notification</c>（程序集 <c>xionglongztz.ToastNotification</c>）后即可调用。
/// </summary>
/// <remarks>
/// <para>用法示例：</para>
/// <code>
/// using xionglongztz.ToastNotification;
///
/// var result = await ToastNotificationApi.ShowAsync(new ToastRequest
/// {
///     Title = "下载完成",
///     Message = "Everywhere 安装包已下载到桌面。",
///     Icon = ToastIcon.Success
/// });
/// </code>
/// <para>所有方法都可以在任意线程调用。模组被禁用或卸载后，接口会自动失效（<see cref="IsAvailable"/> 变为 <see langword="false"/>）。</para>
/// </remarks>
public static class ToastNotificationApi
{
    private static IToastNotificationService? _service;

    /// <summary>默认图标：蓝色 i 信息图标。</summary>
    public static ToastIcon DefaultIcon => ToastIcon.Information;

    /// <summary>当前是否可以使用系统 Toast 通知（模组已启用且后端可用）。</summary>
    public static bool IsAvailable => Volatile.Read(ref _service) is { IsAvailable: true };

    internal static void Attach(IToastNotificationService service) => Volatile.Write(ref _service, service);

    internal static void Detach(IToastNotificationService service) =>
        Interlocked.CompareExchange(ref _service, null, service);

    /// <summary>
    /// 显示一条通知，并等待它被点击、关闭、超时或被取消。
    /// </summary>
    /// <exception cref="InvalidOperationException">模组未启用。</exception>
    /// <exception cref="ArgumentException"><see cref="ToastRequest.Message"/> 为空。</exception>
    public static Task<ToastResult> ShowAsync(ToastRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var service = Volatile.Read(ref _service) ??
            throw new InvalidOperationException("The xionglongztz.toast-notification mod is not active.");
        return service.ShowAsync(request, cancellationToken);
    }

    /// <summary>
    /// 显示一条通知（不等待结果）。返回的句柄可以提前撤销该通知。
    /// </summary>
    /// <param name="request">通知内容。</param>
    /// <param name="onCompleted">通知结束时（任意线程）回调一次，可用于处理按钮点击。</param>
    public static IDisposable Show(ToastRequest request, Action<ToastResult>? onCompleted = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var service = Volatile.Read(ref _service);
        if (service is null)
        {
            onCompleted?.Invoke(new ToastResult(ToastResultKind.Unavailable));
            return NullDisposable.Instance;
        }

        return service.Show(request, onCompleted);
    }
}