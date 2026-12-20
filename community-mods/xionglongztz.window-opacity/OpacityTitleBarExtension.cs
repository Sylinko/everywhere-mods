using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Everywhere.I18N;
using Everywhere.Mods.Api;
using Everywhere.Utilities;
using Tabler.Avalonia;

namespace xionglongztz.WindowOpacity;

/// <summary>
/// 通过 everywhere.api 的标题栏扩展区（<see cref="ChatSlotIds.TitleBarExtensions"/>，即标题栏的 🧩 扩展抽屉）
/// 向聊天窗口标题栏提供一个"窗口透明度"按钮。
/// </summary>
/// <remarks>
/// <para>
/// 该按钮默认固定在标题栏上（<see cref="ChatExtensionPinHint.Pinned"/>，位置与宿主内置标题栏按钮一致：
/// 在标题栏右侧内置按钮组的左侧）；用户可以在 🧩 扩展抽屉或 everywhere.api 的模组设置里取消固定，把按钮收进抽屉。
/// </para>
/// <para>
/// 点击循环三种状态：关闭 → 失焦时变暗 → 始终透明 → 关闭；
/// 处于"失焦时变暗"或"始终透明"时，在按钮上滚动鼠标滚轮每次调整 5% 透明度（50%–100%，静默钳位）。
/// 真正修改窗口透明度由 <see cref="OpacityController"/> 负责。
/// </para>
/// </remarks>
internal sealed class OpacityTitleBarExtension
{
    /// <summary>在 everywhere.api 中注册的贡献 ID（也用于 everywhere.api 记住用户的固定状态）。</summary>
    public const string ContributionId = "xionglongztz.window-opacity";

    private readonly OpacitySettings _settings;
    private readonly OpacityController _controller;

    public OpacityTitleBarExtension(OpacitySettings settings, OpacityController controller)
    {
        _settings = settings;
        _controller = controller;

        Contribution = new ChatActionContribution
        {
            Id = ContributionId,
            TitleKey = new DynamicLocaleKey(LocaleKey.WindowOpacity_Title),
            DefaultPinHint = ChatExtensionPinHint.Pinned,
            IsToggle = true,
            IsEnabled = true,
            IsVisible = true,
            Command = new CycleStateCommand(this),
            IconFactory = CreateIcon,
            AttachInteraction = AttachInteraction
        };

        SyncState();
    }

    /// <summary>
    /// 向 everywhere.api 注册的贡献描述；由模组入口交给 <see cref="IChatUIRegistry.Contribute"/>。
    /// </summary>
    public ChatActionContribution Contribution { get; }

    /// <summary>
    /// 把当前设置同步到贡献描述上：everywhere.api 会订阅 <see cref="ChatActionContribution"/> 的属性变更，
    /// 重新创建图标并重新绑定 Tooltip。
    /// </summary>
    private void SyncState()
    {
        var state = _settings.State;

        // IsChecked 驱动按钮的强调色高亮（与宿主标题栏的 ToggleButton 一致）：只有非"关闭"状态才点亮。
        Contribution.IsChecked = state != OpacitySettings.StateOff;

        // Tooltip 的文本随透明度数值与状态变化，并且跟随界面语言；
        // 重新赋值会触发 ChatActionContribution.PropertyChanged。
        Contribution.TooltipKey = new FormattedDynamicLocaleKey(
            LocaleKey.WindowOpacity_Tooltip,
            _settings.OpacityPercent,
            new DynamicLocaleKey(GetStateLocaleKey(state)));
    }

    private static object GetStateLocaleKey(int state) => state switch
    {
        OpacitySettings.StateDimWhenUnfocused => LocaleKey.WindowOpacity_State_Focus,
        OpacitySettings.StateAlwaysTransparent => LocaleKey.WindowOpacity_State_Always,
        _ => LocaleKey.WindowOpacity_State_Off
    };

    /// <summary>
    /// 为每个实例化的宿主控件创建图标：关闭 = 打叉的眼睛（弱化前景色），
    /// 失焦时变暗 = 空心眼睛，始终透明 = 实心眼睛。
    /// </summary>
    private Control CreateIcon(ChatSurfaceContext surface)
    {
        var state = _settings.State;
        var icon = new TablerIcon
        {
            Kind = state == OpacitySettings.StateOff ? TablerIconKind.EyeOff : TablerIconKind.Eye,
            IsFilled = state == OpacitySettings.StateAlwaysTransparent,
            Size = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (state == OpacitySettings.StateOff)
        {
            icon[!TablerIconBase.ForegroundProperty] = new DynamicResourceExtension("MutedColor");
        }

        return icon;
    }

    /// <summary>
    /// 为每个实例化的按钮挂载滚轮交互，并在控件出现时确保控制器已经接管了聊天窗口
    /// （everywhere.api 比聊天窗口先就绪时，<see cref="IChatWindowController.ActiveWindow"/> 可能还是 null）。
    /// </summary>
    private IDisposable AttachInteraction(ChatSurfaceContext surface, Control control)
    {
        if (surface.Window is { } window)
        {
            _controller.Attach(window);
        }

        void HandlePointerWheelChanged(object? sender, PointerWheelEventArgs e) => OnPointerWheelChanged(e);

        control.PointerWheelChanged += HandlePointerWheelChanged;
        return Disposable.Create(() => control.PointerWheelChanged -= HandlePointerWheelChanged);
    }

    private void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        // "关闭"状态下不拦截滚轮，保持与窗口其它区域一致的行为。
        if (_settings.State == OpacitySettings.StateOff) return;

        var delta = e.Delta.Y;
        if (delta == 0) return;

        // 已到达上下限时同样吞掉滚轮事件，但不改变数值、不提示（静默钳位）。
        e.Handled = true;

        var step = delta > 0 ? OpacitySettings.StepPercent : -OpacitySettings.StepPercent;
        var updated = OpacitySettings.ClampPercent(_settings.OpacityPercent + step);
        if (updated == _settings.OpacityPercent) return;

        // 赋值会由 SettingsEngine 自动持久化，并通过 OpacityController 立即应用新的透明度。
        _settings.OpacityPercent = updated;
        SyncState();
    }

    private void CycleState()
    {
        _settings.State = OpacitySettings.GetNextState(_settings.State);
        SyncState();
    }

    /// <summary>
    /// 点击按钮时切换状态的最小 <see cref="ICommand"/> 实现。
    /// </summary>
    private sealed class CycleStateCommand(OpacityTitleBarExtension owner) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => owner.CycleState();
    }
}