namespace xionglongztz.ToastNotification;

/// <summary>
/// 把工具参数中的图标名称解析为 <see cref="ToastIcon"/>。
/// </summary>
internal static class ToastIconParser
{
    public static bool TryParse(string? text, out ToastIcon icon)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            icon = ToastIcon.Information;
            return true;
        }

        var normalized = text.Trim().ToLowerInvariant()
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);

        switch (normalized)
        {
            case "information":
            case "info":
            case "i":
                icon = ToastIcon.Information;
                return true;
            case "warning":
            case "warn":
                icon = ToastIcon.Warning;
                return true;
            case "error":
            case "fail":
            case "failed":
                icon = ToastIcon.Error;
                return true;
            case "success":
            case "ok":
            case "check":
            case "completed":
                icon = ToastIcon.Success;
                return true;
            case "question":
            case "help":
                icon = ToastIcon.Question;
                return true;
            case "shield":
            case "security":
            case "permission":
                icon = ToastIcon.Shield;
                return true;
            case "everywhere":
            case "evy":
            case "app":
            case "logo":
                icon = ToastIcon.Everywhere;
                return true;
            case "none":
            case "off":
            case "noicon":
                icon = ToastIcon.None;
                return true;
            default:
                icon = ToastIcon.Information;
                return false;
        }
    }
}