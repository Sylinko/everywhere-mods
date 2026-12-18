using System.Text;
using System.Xml.Linq;

namespace xionglongztz.ToastNotification.Internal;

/// <summary>
/// 生成 Windows ToastGeneric 通知的 XML 负载，并解析激活参数。
/// 纯函数实现，便于单元测试。
/// </summary>
internal static class ToastXmlBuilder
{
    private const string ArgumentPrefix = "everywhere-toast:";

    public static string BuildArguments(string id) => $"{ArgumentPrefix}{id}:body";

    public static string BuildActionArguments(string id, int actionIndex) => $"{ArgumentPrefix}{id}:action:{actionIndex}";

    /// <summary>
    /// 生成完整的 &lt;toast&gt; XML。调用方负责保证 <paramref name="presentation"/> 已归一化。
    /// </summary>
    public static string Build(ToastPresentation presentation)
    {
        var binding = new XElement(
            "binding",
            new XAttribute("template", "ToastGeneric"));

        if (!string.IsNullOrWhiteSpace(presentation.Title))
        {
            binding.Add(new XElement("text", Sanitize(presentation.Title)));
        }

        binding.Add(
            new XElement(
                "text",
                new XAttribute("hint-maxLines", presentation.Duration == ToastDuration.Long ? 4 : 2),
                Sanitize(presentation.Message)));

        if (!string.IsNullOrWhiteSpace(presentation.IconFilePath))
        {
            binding.Add(
                new XElement(
                    "image",
                    new XAttribute("placement", "appLogoOverride"),
                    new XAttribute("hint-crop", "circle"),
                    new XAttribute("src", ToFileUri(presentation.IconFilePath))));
        }

        var toast = new XElement(
            "toast",
            new XAttribute("activationType", "foreground"),
            new XAttribute("launch", BuildArguments(presentation.Id)));

        if (presentation.Duration == ToastDuration.Long)
        {
            toast.Add(new XAttribute("duration", "long"));
        }

        toast.Add(new XElement("visual", binding));

        var actions = presentation.Actions;
        if (actions.Count > 0)
        {
            var actionsElement = new XElement("actions");
            for (var i = 0; i < actions.Count && i < 5; i++)
            {
                var action = actions[i];
                var actionElement = new XElement(
                    "action",
                    new XAttribute("content", Sanitize(action.Content)),
                    new XAttribute("arguments", BuildActionArguments(presentation.Id, i)),
                    new XAttribute("activationType", "foreground"));
                if (ToButtonStyle(action.Style) is { } style)
                {
                    actionElement.Add(new XAttribute("hint-buttonStyle", style));
                }

                actionsElement.Add(actionElement);
            }

            toast.Add(actionsElement);
        }

        if (presentation.IsSilent)
        {
            toast.Add(new XElement("audio", new XAttribute("silent", "true")));
        }

        return new XDocument(toast).ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>
    /// 解析激活参数；<paramref name="actionIndex"/> 为 -1 表示点击了通知正文。
    /// </summary>
    public static bool TryParseArgument(string? argument, string expectedId, out int actionIndex)
    {
        actionIndex = -1;
        if (string.IsNullOrEmpty(argument) || !argument.StartsWith(ArgumentPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var payload = argument[ArgumentPrefix.Length..];
        var separator = payload.IndexOf(':');
        if (separator <= 0)
        {
            return false;
        }

        var id = payload[..separator];
        if (!string.Equals(id, expectedId, StringComparison.Ordinal))
        {
            return false;
        }

        var tail = payload[(separator + 1)..];
        if (tail == "body")
        {
            actionIndex = -1;
            return true;
        }

        const string actionPrefix = "action:";
        if (tail.StartsWith(actionPrefix, StringComparison.Ordinal) &&
            int.TryParse(tail[actionPrefix.Length..], out var index) &&
            index >= 0)
        {
            actionIndex = index;
            return true;
        }

        return false;
    }

    private static string? ToButtonStyle(ToastButtonStyle style) => style switch
    {
        ToastButtonStyle.Success => "Success",
        ToastButtonStyle.Critical => "Critical",
        ToastButtonStyle.Warning => "Warning",
        ToastButtonStyle.Info => "Info",
        _ => null
    };

    private static string ToFileUri(string path)
    {
        try
        {
            return new Uri(Path.GetFullPath(path)).AbsoluteUri;
        }
        catch (UriFormatException)
        {
            return path.Replace('\\', '/');
        }
    }

    /// <summary>
    /// 移除 XML 1.0 不允许出现的控制字符，避免 XDocument 序列化抛异常。
    /// </summary>
    private static string Sanitize(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is '\t' or '\n' or '\r' || (c >= 0x20 && c != 0xFFFE && c != 0xFFFF))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}