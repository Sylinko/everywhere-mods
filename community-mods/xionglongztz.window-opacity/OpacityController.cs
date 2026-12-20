using System.ComponentModel;
using Avalonia.Controls;

namespace xionglongztz.WindowOpacity;

/// <summary>
/// 把 <see cref="OpacitySettings"/> 应用到聊天窗口：监听窗口的激活状态，
/// 并在窗口真正处于半透明状态时移除宿主的丙烯酸（高斯）模糊背景。
/// </summary>
/// <remarks>
/// 所有成员都必须在 UI 线程调用：窗口的 Opacity 与 TransparencyLevelHint 都是 UI 线程亲和的属性。
/// </remarks>
internal sealed class OpacityController : IDisposable
{
    private readonly OpacitySettings _settings;
    private Window? _window;
    private WindowTransparencyLevel[]? _originalTransparencyLevelHint;
    private bool _isBlurRemoved;
    private bool _isDisposed;

    public OpacityController(OpacitySettings settings)
    {
        _settings = settings;
        _settings.PropertyChanged += HandleSettingsPropertyChanged;
    }

    /// <summary>
    /// 接管指定窗口的透明度；重复传入同一个窗口只会重新应用当前设置。
    /// </summary>
    /// <param name="window">要接管的聊天窗口。</param>
    public void Attach(Window window)
    {
        if (_isDisposed) return;

        if (!ReferenceEquals(_window, window))
        {
            DetachWindow();
            _window = window;
            window.Activated += HandleWindowActivated;
            window.Deactivated += HandleWindowDeactivated;
        }

        Apply();
    }

    /// <summary>
    /// 解除对窗口的接管，并把宿主窗口恢复到本模组接管之前的外观（不透明）。
    /// </summary>
    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _settings.PropertyChanged -= HandleSettingsPropertyChanged;
        DetachWindow();
    }

    /// <summary>
    /// 停止监听窗口与设置变化，并把宿主窗口的透明度恢复为 1。必须在 UI 线程调用。
    /// </summary>
    private void DetachWindow()
    {
        if (_window is not { } window) return;

        window.Activated -= HandleWindowActivated;
        window.Deactivated -= HandleWindowDeactivated;
        _window = null;
        RestoreWindow(window);
    }

    private void HandleSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(OpacitySettings.State) or nameof(OpacitySettings.OpacityPercent))
        {
            Apply();
        }
    }

    private void HandleWindowActivated(object? sender, EventArgs e) => Apply();

    private void HandleWindowDeactivated(object? sender, EventArgs e) => Apply();

    private void Apply()
    {
        if (_isDisposed || _window is not { } window) return;

        var target = _settings.State switch
        {
            OpacitySettings.StateDimWhenUnfocused => window.IsActive ? 1d : _settings.OpacityPercent / 100d,
            OpacitySettings.StateAlwaysTransparent => _settings.OpacityPercent / 100d,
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

    /// <summary>
    /// 把宿主窗口恢复到本模组接管之前的外观：不透明，并还原丙烯酸（高斯）模糊背景。
    /// </summary>
    private void RestoreWindow(Window window)
    {
        RestoreTransparencyHint(window);
        window.Opacity = 1d;
        _originalTransparencyLevelHint = null;
    }
}