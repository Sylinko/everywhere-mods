using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;

namespace xionglongztz.ChatTitleBar;

/// <summary>
/// 聊天窗口标题栏按钮的抽象基类。
/// </summary>
/// <remarks>
/// 其它模组继承此类并实例化自己的按钮，然后调用 <see cref="ChatWindowTitleBar.Register"/> 注册，
/// 按钮就会出现在聊天窗口标题栏右上角、宿主内置按钮的左侧。
/// <para>
/// 基类构造函数已经套用宿主标题栏按钮的统一外观与行为：添加 <c>TitleBar</c> 样式类
/// （28×28 圆形按钮、无内边距、无边框，并让内嵌的 <c>TablerIcon</c> 居中），
/// 禁用键盘焦点，并把控件标记为标题栏的“用户交互元素”，避免点击被当作拖动窗口。
/// 子类只需要设置 <see cref="Avalonia.Controls.ContentControl.Content"/>（例如一个 <c>TablerIcon</c>）、
/// <c>ToolTip</c>、<c>Command</c> 或事件处理即可。
/// </para>
/// </remarks>
public abstract class ChatWindowTitleBarButton : Button
{
    protected ChatWindowTitleBarButton()
    {
        Classes.Add("TitleBar");
        Focusable = false;
        WindowDecorationProperties.SetElementRole(this, WindowDecorationsElementRole.User);
    }

    /// <summary>
    /// 按钮的唯一标识，建议使用“模组 ID + 名称”的形式（例如 <c>xionglongztz.window-opacity</c>）。
    /// </summary>
    public abstract string Id { get; }
}