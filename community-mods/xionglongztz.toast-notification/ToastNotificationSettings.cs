using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using Everywhere.Configuration;
using Everywhere.I18N;

namespace xionglongztz.ToastNotification;

/// <summary>
/// 模组设置（持久化在 <c>DataDirectory/settings.json</c>，并在模组详情页展示）。
/// </summary>
[GeneratedSettingsItems]
public sealed partial class ToastNotificationSettings : ObservableObject
{
    /// <summary>回答生成完成且聊天窗口不在前台时，是否弹出通知。</summary>
    [ObservableProperty]
    [DynamicLocaleKey(
        LocaleKey.ToastNotificationSettings_NotifyOnResponseCompleted_Header,
        LocaleKey.ToastNotificationSettings_NotifyOnResponseCompleted_Description)]
    public partial bool NotifyOnResponseCompleted { get; set; } = true;

    /// <summary>需要用户审批操作且聊天窗口不在前台时，是否弹出带“允许/拒绝”按钮的通知。</summary>
    [ObservableProperty]
    [DynamicLocaleKey(
        LocaleKey.ToastNotificationSettings_NotifyOnApprovalRequired_Header,
        LocaleKey.ToastNotificationSettings_NotifyOnApprovalRequired_Description)]
    public partial bool NotifyOnApprovalRequired { get; set; } = true;

    /// <summary>助手向用户提问且聊天窗口不在前台时，是否弹出提醒通知。</summary>
    [ObservableProperty]
    [DynamicLocaleKey(
        LocaleKey.ToastNotificationSettings_NotifyOnUserQuestion_Header,
        LocaleKey.ToastNotificationSettings_NotifyOnUserQuestion_Description)]
    public partial bool NotifyOnUserQuestion { get; set; } = true;

    /// <summary>是否仅在 Everywhere 的任意窗口都不处于焦点时弹出上述通知。</summary>
    [ObservableProperty]
    [DynamicLocaleKey(
        LocaleKey.ToastNotificationSettings_OnlyWhenEverywhereNotFocused_Header,
        LocaleKey.ToastNotificationSettings_OnlyWhenEverywhereNotFocused_Description)]
    public partial bool OnlyWhenEverywhereNotFocused { get; set; } = true;
}

/// <summary>
/// 提供显式设置元数据（由源生成器实现）。
/// </summary>
[GeneratedSettingsDescriptor(typeof(ToastNotificationSettings))]
public partial class ToastNotificationSettingsDescriptors;

/// <summary>
/// 模组私有的 JSON 序列化上下文，避免触碰宿主的全局序列化缓存。
/// </summary>
[JsonSerializable(typeof(ToastNotificationSettings))]
internal partial class ToastNotificationSettingsJsonSerializerContext : JsonSerializerContext;