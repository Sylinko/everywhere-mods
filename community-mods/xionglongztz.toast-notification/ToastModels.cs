namespace xionglongztz.ToastNotification;

/// <summary>
/// 通知左侧显示的图标。默认使用 <see cref="Information"/>（蓝色 i 图标）。
/// </summary>
public enum ToastIcon
{
    /// <summary>蓝色信息图标（默认）。</summary>
    Information = 0,

    /// <summary>琥珀色感叹号警告图标。</summary>
    Warning = 1,

    /// <summary>红色叉号错误图标。</summary>
    Error = 2,

    /// <summary>绿色对勾成功图标。</summary>
    Success = 3,

    /// <summary>紫色问号图标。</summary>
    Question = 4,

    /// <summary>青色盾牌图标。</summary>
    Shield = 5,

    /// <summary>Everywhere 应用图标。</summary>
    Everywhere = 6,

    /// <summary>不显示图标。</summary>
    None = 7
}

/// <summary>
/// 通知在屏幕上停留的时长。
/// </summary>
public enum ToastDuration
{
    /// <summary>系统默认时长（约 5 秒）。</summary>
    Default = 0,

    /// <summary>较长时长（约 25 秒），适合需要阅读或操作的通知。</summary>
    Long = 1
}

/// <summary>
/// 通知下方操作按钮的强调样式。
/// </summary>
public enum ToastButtonStyle
{
    /// <summary>默认样式。</summary>
    Default = 0,

    /// <summary>成功（绿色）样式。</summary>
    Success = 1,

    /// <summary>危险（红色）样式。</summary>
    Critical = 2,

    /// <summary>警告（黄色）样式。</summary>
    Warning = 3,

    /// <summary>信息（蓝色）样式。</summary>
    Info = 4
}

/// <summary>
/// 通知上的一个操作按钮。
/// </summary>
/// <param name="Content">按钮文字，例如“允许”。</param>
/// <param name="Arguments">点击按钮后由 <see cref="ToastResult.Action"/> 原样返回给调用方的参数。</param>
public sealed record ToastAction(string Content, string Arguments)
{
    /// <summary>按钮的强调样式。</summary>
    public ToastButtonStyle Style { get; init; } = ToastButtonStyle.Default;
}

/// <summary>
/// 一条系统 Toast 通知的内容描述。
/// </summary>
public sealed record ToastRequest
{
    /// <summary>通知正文，必填。</summary>
    public required string Message { get; init; }

    /// <summary>通知标题（可选）。</summary>
    public string? Title { get; init; }

    /// <summary>通知图标，默认 <see cref="ToastIcon.Information"/>。</summary>
    public ToastIcon Icon { get; init; } = ToastIcon.Information;

    /// <summary>可选的操作按钮（最多 5 个）。点击后通过 <see cref="ToastResult.Action"/> 返回对应参数。</summary>
    public IReadOnlyList<ToastAction>? Actions { get; init; }

    /// <summary>是否静音（不播放提示音）。</summary>
    public bool IsSilent { get; init; }

    /// <summary>通知停留时长。</summary>
    public ToastDuration Duration { get; init; }

    /// <summary>
    /// 可选的通知过期时间。到期后通知会从操作中心移除；<see langword="null"/> 表示使用系统默认（保留在操作中心直到用户清除）。
    /// </summary>
    public TimeSpan? Expiration { get; init; }

    /// <summary>
    /// 可选的通知标签。相同标签的新通知会替换旧通知；<see langword="null"/> 时由系统生成唯一标签。
    /// </summary>
    public string? Tag { get; init; }
}

/// <summary>
/// 通知结束的方式。
/// </summary>
public enum ToastResultKind
{
    /// <summary>用户点击了通知正文或某个操作按钮。</summary>
    Activated = 0,

    /// <summary>通知被用户关闭或被程序移除。</summary>
    Dismissed = 1,

    /// <summary>通知超时（过期）被系统移除。</summary>
    TimedOut = 2,

    /// <summary>系统未能显示通知（例如通知被系统禁用）。</summary>
    Failed = 3,

    /// <summary>调用方取消等待，或通知在显示前被撤销。</summary>
    Canceled = 4,

    /// <summary>当前平台或宿主环境不支持系统 Toast 通知。</summary>
    Unavailable = 5
}

/// <summary>
/// 一条通知的结束结果。
/// </summary>
/// <param name="Kind">结束方式。</param>
/// <param name="Action">当用户点击操作按钮时，对应的按钮；点击通知正文时为 <see langword="null"/>。</param>
public sealed record ToastResult(ToastResultKind Kind, ToastAction? Action = null)
{
    /// <summary>是否由用户点击触发。</summary>
    public bool IsActivated => Kind == ToastResultKind.Activated;

    /// <summary>被点击按钮的 <see cref="ToastAction.Arguments"/>。</summary>
    public string? Argument => Action?.Arguments;
}