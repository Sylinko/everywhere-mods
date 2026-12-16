using Avalonia.Controls;
using Tabler.Avalonia;
using xionglongztz.ChatTitleBar;

namespace xionglongztz.ChatTitleBarDemo;

public sealed class DemoTitleBarButton : ChatWindowTitleBarButton
{
    public override string Id => "xionglongztz.chat-titlebar-demo";

    public DemoTitleBarButton()
    {
        Content = new TablerIcon
        {
            Kind = TablerIconKind.Eye,
            Size = 16
        };
        ToolTip.SetTip(this, "Chat Title Bar Demo");
    }
}