using Everywhere.Chat.Plugins;
using Everywhere.I18N;

namespace xionglongztz.ToastNotification;

/// <summary>
/// 把聊天插件提供的 <see cref="ChatPluginDisplayBlock"/> 树提取为审批请求的“说明文字”；
/// 脚本/命令/差异等具体内容不放进通知正文，用户点击通知后在聊天窗口中查看。
/// </summary>
internal static class DisplayBlockText
{
    /// <summary>
    /// 提取审批请求的说明文字（合并为一行；没有说明文字时返回空字符串）。
    /// </summary>
    public static string ExtractDescription(ChatPluginDisplayBlock? block)
    {
        if (block is null)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        Collect(block, parts);
        return PlainText.Collapse(string.Join(' ', parts));
    }

    private static void Collect(ChatPluginDisplayBlock? block, List<string> parts)
    {
        switch (block)
        {
            case null:
                return;

            case ChatPluginContainerDisplayBlock container:
                foreach (var child in container)
                {
                    Collect(child, parts);
                }

                return;

            case ChatPluginTextDisplayBlock text:
                Add(text.Text);
                return;

            case ChatPluginDynamicLocaleKeyDisplayBlock localeKey:
                Add(ResolveKey(localeKey.Key));
                return;

            case ChatPluginMarkdownDisplayBlock markdown:
                Add(markdown.ToString());
                return;

            case ChatPluginProgressDisplayBlock progress:
                Add(ResolveKey(progress.HeaderKey));
                return;

            case ChatPluginFileReferencesDisplayBlock files:
                foreach (var reference in files.References)
                {
                    Add(Path.GetFileName(reference.FullPath));
                }

                return;

            case ChatPluginUrlsDisplayBlock urls:
                foreach (var url in urls.Urls)
                {
                    Add(ResolveKey(url.DisplayNameKey));
                }

                return;
        }

        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            parts.Add(value);
        }
    }

    private static string? ResolveKey(IDynamicLocaleKey? key)
    {
        if (key is null) return null;
        try
        {
            return key.ToString();
        }
        catch
        {
            return null;
        }
    }
}