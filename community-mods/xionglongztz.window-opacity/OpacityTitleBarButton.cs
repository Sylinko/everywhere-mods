using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Everywhere.I18N;
using ShadUI;
using Tabler.Avalonia;
using xionglongztz.ChatTitleBar;

namespace xionglongztz.WindowOpacity;

/// <summary>
/// 聊天窗口标题栏上的“窗口透明度”按钮。
/// </summary>
/// <remarks>
/// 三态循环（点击切换）：
/// <list type="number">
/// <item>关闭：窗口保持宿主默认外观（不透明）。</item>
/// <item>失焦变暗：窗口失去焦点时变为设定的透明度，恢复焦点时恢复不透明。</item>
/// <item>始终透明：无论窗口是否有焦点都保持设定的透明度。</item>
/// </list>
/// 处于状态 1 或 2 时，在按钮上滚动鼠标滚轮可以每次 ±5% 调整透明度（50%–100%，静默钳位）。
/// 状态 1 与状态 2 共用同一个透明度数值。
/// </remarks>
public sealed class OpacityTitleBarButton : ChatWindowTitleBarButton
{
    public const int MinPercent = 50;
    public const int MaxPercent = 100;
    public const int StepPercent = 5;
    public const int DefaultPercent = 70;

    private const int StateOff = 0;
    private const int StateDimWhenUnfocused = 1;
    private const int StateAlwaysTransparent = 2;

    private readonly OpacitySettings _settings;
    private readonly TablerIcon _icon;
    private readonly TextBlock _tooltipText;
    private readonly DynamicLocaleKey _tooltipLocaleKey = new(LocaleKey.WindowOpacity_Tooltip);
    private IDisposable? _tooltipLocaleSubscription;
    private Window? _window;
    private bool _isDetached;
    private WindowTransparencyLevel[]? _originalTransparencyLevelHint;
    private bool _isBlurRemoved;

    /// <inheritdoc />
    public override string Id => "xionglongztz.window-opacity";

    public OpacityTitleBarButton(OpacitySettings settings)
    {
        _settings = settings;

        // 防御性归一化：例如用户手工编辑 settings.json 写入了越界值。
        settings.OpacityPercent = Math.Clamp(settings.OpacityPercent, MinPercent, MaxPercent);
        settings.State = Math.Clamp(settings.State, StateOff, StateAlwaysTransparent);

        _icon = new TablerIcon { Size = 16 };
        Content = _icon;

        // 与宿主标题栏的“固定窗口”按钮一致：预留 1.5 的边框厚度，
        // 模式 1 时用主题强调色描出一圈圆形外框（模式 2 改用强调色实心圆底）。
        BorderThickness = new Thickness(1.5);

        _tooltipText = new TextBlock();
        ToolTip.SetTip(this, _tooltipText);

        Click += HandleClick;
        _tooltipLocaleSubscription = _tooltipLocaleKey.Subscribe(new LocaleObserver(UpdateToolTipText));
        UpdateVisualState();
    }

    /// <summary>
    /// 停止监听窗口与语言变化，并把宿主窗口的透明度恢复为 1。必须在 UI 线程调用。
    /// </summary>
    public void DetachFromWindow()
    {
        if (_isDetached) return;
        _isDetached = true;

        Click -= HandleClick;
        _tooltipLocaleSubscription?.Dispose();
        _tooltipLocaleSubscription = null;

        if (_window is { } window)
        {
            window.Activated -= HandleWindowActivated;
            window.Deactivated -= HandleWindowDeactivated;
            _window = null;
            RestoreWindow(window);
        }
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (_isDetached) return;
        if (TopLevel.GetTopLevel(this) is not Window window) return;
        if (ReferenceEquals(_window, window)) return;

        DetachWindowCore();
        _window = window;
        window.Activated += HandleWindowActivated;
        window.Deactivated += HandleWindowDeactivated;
        ApplyOpacity();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        // 标题栏按钮被移除（例如扩展 API 或本模组被禁用）时，撤销对窗口的影响。
        DetachWindowCore();
        base.OnDetachedFromVisualTree(e);
    }

    /// <inheritdoc />
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);

        if (_isDetached || _settings.State == StateOff) return;
        var delta = e.Delta.Y;
        if (delta == 0) return;

        // 已到达上下限时同样吞掉滚轮事件，但不改变数值、不提示（静默钳位）。
        e.Handled = true;

        var step = delta > 0 ? StepPercent : -StepPercent;
        var updated = Math.Clamp(_settings.OpacityPercent + step, MinPercent, MaxPercent);
        if (updated != _settings.OpacityPercent)
        {
            _settings.OpacityPercent = updated;
        }

        UpdateToolTipText();
        ApplyOpacity();
    }

    private void HandleClick(object? sender, RoutedEventArgs e)
    {
        if (_isDetached) return;

        _settings.State = (_settings.State + 1) % 3;
        UpdateVisualState();
    }

    private void HandleWindowActivated(object? sender, EventArgs e) => ApplyOpacity();

    private void HandleWindowDeactivated(object? sender, EventArgs e) => ApplyOpacity();

    private void DetachWindowCore()
    {
        if (_window is not { } window) return;

        window.Activated -= HandleWindowActivated;
        window.Deactivated -= HandleWindowDeactivated;
        _window = null;
        RestoreWindow(window);
    }

    /// <summary>
    /// 把宿主窗口恢复到本模组接管之前的外观：不透明，并还原丙烯酸（高斯）模糊背景。
    /// </summary>
    private void RestoreWindow(Window window)
    {
        RestoreTransparencyHint(window);
        window.Opacity = 1d;
        _originalTransparencyLevelHint = null;
    }

    private void UpdateVisualState()
    {
        switch (_settings.State)
        {
            case StateDimWhenUnfocused:
                // 模式 1（失焦时变暗）：实心眼睛图标 + 圆形外圈高亮（与“固定窗口”按钮的置顶状态一致）。
                _icon.Kind = TablerIconKind.Eye;
                _icon.IsFilled = true;
                _icon[!TablerIconBase.ForegroundProperty] = new DynamicResourceExtension("ForegroundColor");
                this[!BorderBrushProperty] = new DynamicResourceExtension("PrimaryColor50");
                Background = null;
                this[!ButtonAssist.HoverBackgroundProperty] = new DynamicResourceExtension("GhostColor");
                break;
            case StateAlwaysTransparent:
                // 模式 2（始终透明）：实心圆圈高亮，图标前景色使用与强调色背景配对的前景色（随主题/强调色自适应）。
                _icon.Kind = TablerIconKind.Eye;
                _icon.IsFilled = true;
                _icon[!TablerIconBase.ForegroundProperty] = new DynamicResourceExtension("PrimaryForegroundColor");
                BorderBrush = null;
                this[!BackgroundProperty] = new DynamicResourceExtension("PrimaryColor75");
                this[!ButtonAssist.HoverBackgroundProperty] = new DynamicResourceExtension("PrimaryColor75");
                break;
            default:
                _icon.Kind = TablerIconKind.EyeOff;
                _icon.IsFilled = false;
                _icon[!TablerIconBase.ForegroundProperty] = new DynamicResourceExtension("MutedColor");
                BorderBrush = null;
                Background = null;
                this[!ButtonAssist.HoverBackgroundProperty] = new DynamicResourceExtension("GhostColor");
                break;
        }

        UpdateToolTipText();
        ApplyOpacity();
    }

    private void UpdateToolTipText()
    {
        var stateText = _settings.State switch
        {
            StateDimWhenUnfocused => DynamicLocaleKey.Resolve(LocaleKey.WindowOpacity_State_Focus),
            StateAlwaysTransparent => DynamicLocaleKey.Resolve(LocaleKey.WindowOpacity_State_Always),
            _ => DynamicLocaleKey.Resolve(LocaleKey.WindowOpacity_State_Off)
        };

        var template = _tooltipLocaleKey.ToString() ?? string.Empty;
        try
        {
            _tooltipText.Text = string.Format(template, _settings.OpacityPercent, stateText);
        }
        catch (FormatException)
        {
            _tooltipText.Text = template;
        }
    }

    private void ApplyOpacity()
    {
        if (_window is not { } window) return;

        var target = _settings.State switch
        {
            StateDimWhenUnfocused => window.IsActive ? 1d : _settings.OpacityPercent / 100d,
            StateAlwaysTransparent => _settings.OpacityPercent / 100d,
            _ => 1d
        };

        if (Math.Abs(window.Opacity - target) > 0.0001d)
        {
            window.Opacity = target;
        }

        // 窗口真正处于半透明状态时，去掉宿主的 AcrylicBlur（高斯模糊）背景：
        // 模糊会把窗口背后的内容糊成一片，透明时看不清后面的文章/界面。
        // 改用 Transparent：保留逐像素透明（window.Opacity 仍然生效），但背景不再模糊。
        // 窗口恢复不透明后，还原宿主原本的 TransparencyLevelHint。
        ApplyTransparencyHint(window, target < 0.9999d);
    }

    private void ApplyTransparencyHint(Window window, bool removeBlur)
    {
        if (removeBlur == _isBlurRemoved) return;

        if (removeBlur)
        {
            _originalTransparencyLevelHint ??= window.TransparencyLevelHint.ToArray();
            window.TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
            _isBlurRemoved = true;
        }
        else
        {
            RestoreTransparencyHint(window);
        }
    }

    private void RestoreTransparencyHint(Window window)
    {
        if (!_isBlurRemoved) return;

        _isBlurRemoved = false;
        if (_originalTransparencyLevelHint is { Length: > 0 } original)
        {
            window.TransparencyLevelHint = original;
        }
    }

    private sealed class LocaleObserver(Action onChanged) : IObserver<object?>
    {
        public void OnNext(object? value) => onChanged();

        public void OnCompleted() { }

        public void OnError(Exception error) { }
    }
}