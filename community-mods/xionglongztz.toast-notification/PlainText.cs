using System.Text.RegularExpressions;

namespace xionglongztz.ToastNotification;

/// <summary>
/// 把富文本（Markdown 或带换行的普通文本）压缩成适合放进通知的纯文本摘要。
/// </summary>
internal static class PlainText
{
    private static readonly Regex FencedCodeBlock = new(@"```[^\n]*\n?([\s\S]*?)```", RegexOptions.Compiled);
    private static readonly Regex Image = new(@"!\[([^\]]*)\]\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex Link = new(@"\[([^\]]*)\]\([^)]*\)", RegexOptions.Compiled);
    private static readonly Regex InlineCode = new(@"`([^`]*)`", RegexOptions.Compiled);
    private static readonly Regex HtmlTag = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex LinePrefix = new(@"^\s{0,3}(?:#{1,6}\s+|>\s?|[-*+]\s+|\d+[.)]\s+)+", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex Emphasis = new(@"(\*\*|__|~~|==|\*|_|`)", RegexOptions.Compiled);
    private static readonly Regex TableDivider = new(@"^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    /// <summary>
    /// 将 Markdown 文本转换为单行纯文本摘要（最多 <paramref name="maxLength"/> 个字符）。
    /// </summary>
    public static string FromMarkdown(string? markdown, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        var text = FencedCodeBlock.Replace(markdown, match => " " + match.Groups[1].Value + " ");
        text = Image.Replace(text, match => match.Groups[1].Value);
        text = Link.Replace(text, match => match.Groups[1].Value);
        text = InlineCode.Replace(text, match => match.Groups[1].Value);
        text = HtmlTag.Replace(text, " ");
        text = TableDivider.Replace(text, " ");
        text = LinePrefix.Replace(text, string.Empty);
        text = Emphasis.Replace(text, string.Empty);
        text = text.Replace('|', ' ');
        return Truncate(Collapse(text), maxLength);
    }

    /// <summary>
    /// 合并空白字符为单个空格并去除首尾空白。
    /// </summary>
    public static string Collapse(string? text)
    {
        return string.IsNullOrWhiteSpace(text) ? string.Empty : Whitespace.Replace(text, " ").Trim();
    }

    public static string Truncate(string value, int maxLength)
    {
        if (maxLength <= 0)
        {
            return string.Empty;
        }

        return value.Length <= maxLength ? value : value[..(maxLength - 1)].TrimEnd() + "…";
    }
}