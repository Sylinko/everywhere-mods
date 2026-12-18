using System.ComponentModel;
using DynamicData;
using Everywhere.Chat.Permissions;
using Everywhere.Chat.Plugins;
using Everywhere.Harness;
using Everywhere.I18N;
using Microsoft.Extensions.Logging;
using Tabler.Avalonia;

namespace xionglongztz.ToastNotification;

/// <summary>
/// 向助手暴露 <c>send_notification</c> 工具：调用后立即发送一条 Windows 系统 Toast 通知。
/// </summary>
internal sealed class ToastNotificationChatPlugin : ModChatPlugin
{
    private readonly ToastNotificationService _toastService;
    private readonly ILogger _logger;

    /// <inheritdoc />
    public override IDynamicLocaleKey HeaderKey { get; } = new DynamicLocaleKey(LocaleKey.ToastNotification_Plugin_Header);

    /// <inheritdoc />
    public override IDynamicLocaleKey DescriptionKey { get; } = new DynamicLocaleKey(LocaleKey.ToastNotification_Plugin_Description);

    /// <inheritdoc />
    public override TablerIconKind? Icon => TablerIconKind.Bell;

    public ToastNotificationChatPlugin(ToastNotificationService toastService, ILogger logger) : base("toast_notification")
    {
        _toastService = toastService;
        _logger = logger;
        _functionsSource.Add(new NativeChatFunction(SendNotificationAsync, ChatFunctionPermissions.None));
    }

    [ChatFunction("send_notification")]
    [Description(
        "Send a Windows system toast notification to the user immediately. " +
        "Use it to notify the user about completed tasks, reminders, or important information they should notice.")]
    [DynamicLocaleKey(
        LocaleKey.ToastNotification_SendNotification_Header,
        LocaleKey.ToastNotification_SendNotification_Description)]
    private Task<string> SendNotificationAsync(
        [Description("Notification body text shown in the toast. Keep it concise: 1-3 short lines.")]
        string message,
        [Description("Optional short notification title, such as the task or topic name.")]
        string? title = null,
        [Description(
            "Optional icon on the left of the notification. " +
            "One of: information (default, blue i icon), warning, error, success, question, shield, everywhere (Everywhere app icon), none.")]
        string? icon = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return Task.FromResult("Notification was not sent: message must not be empty.");
        }

        var iconParsed = ToastIconParser.TryParse(icon, out var resolvedIcon);
        if (!_toastService.IsAvailable)
        {
            return Task.FromResult("Notification was not sent: the system toast backend is unavailable.");
        }

        try
        {
            _toastService.Show(
                new ToastRequest
                {
                    Title = title,
                    Message = message,
                    Icon = resolvedIcon
                },
                onCompleted: null);

            var result = $"Notification displayed (icon: {resolvedIcon}).";
            if (!iconParsed)
            {
                result += $" Unknown icon '{icon}' was replaced with the default information icon.";
            }

            return Task.FromResult(result);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "send_notification failed.");
            return Task.FromResult($"Notification was not sent: {exception.Message}");
        }
    }
}