using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;

namespace xionglongztz.ToastNotification;

/// <summary>
/// 跟踪 Everywhere 的所有窗口（聊天窗口、主窗口等）是否处于焦点。
/// 只要任意一个 Everywhere 窗口可见且处于激活状态，就认为 Everywhere 位于前台。
/// 只在 UI 线程上操作 Avalonia 对象。
/// </summary>
internal sealed class EverywhereFocusWatcher : IDisposable
{
    private const int RetryIntervalSeconds = 2;
    private const int MaxRetryCount = 150;

    private readonly ILogger _logger;
    private readonly HashSet<Window> _trackedWindows = [];

    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private INotifyCollectionChanged? _windowCollection;
    private DispatcherTimer? _retryTimer;
    private int _retryCount;
    private bool _isFocused;
    private bool _disposed;

    /// <summary>焦点状态发生变化时触发（UI 线程）。</summary>
    public event Action? StateChanged;

    /// <summary>Everywhere 是否有任意窗口当前位于前台（可见且处于焦点）。</summary>
    public bool IsEverywhereFocused => _isFocused;

    public bool IsAttached => _desktop is not null;

    public EverywhereFocusWatcher(ILogger logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// 开始跟踪 Everywhere 窗口焦点。必须在 UI 线程调用。
    /// 桌面生命周期尚未就绪时会自动重试，直到就绪或模组被卸载。
    /// </summary>
    public void Attach()
    {
        if (_disposed) return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(Attach);
            return;
        }

        if (_desktop is not null) return;

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            ScheduleRetry("the desktop application lifetime is not available yet");
            return;
        }

        StopRetryTimer();
        _desktop = desktop;

        if (desktop.Windows is INotifyCollectionChanged observable)
        {
            _windowCollection = observable;
            observable.CollectionChanged += HandleWindowsChanged;
        }

        foreach (var window in desktop.Windows)
        {
            TrackWindow(window);
        }

        _logger.LogInformation("Tracking Everywhere window focus ({Count} window(s)).", _trackedWindows.Count);
        UpdateFocusedState();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopRetryTimer();

        if (_windowCollection is { } collection)
        {
            _windowCollection = null;
            try
            {
                collection.CollectionChanged -= HandleWindowsChanged;
            }
            catch
            {
                // Ignore teardown failures during process shutdown.
            }
        }

        foreach (var window in _trackedWindows.ToArray())
        {
            UntrackWindow(window);
        }

        _trackedWindows.Clear();
        _desktop = null;
        _isFocused = false;
    }

    private void ScheduleRetry(string reason)
    {
        if (_disposed) return;

        if (_retryTimer is null)
        {
            _logger.LogDebug("Waiting for the Everywhere windows: {Reason}.", reason);
            var timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(RetryIntervalSeconds)
            };
            timer.Tick += HandleRetryTick;
            _retryTimer = timer;
            timer.Start();
        }

        _retryCount++;
        if (_retryCount == MaxRetryCount)
        {
            _logger.LogWarning(
                "Everywhere windows were not found after {Count} attempts; background notification triggers are disabled.",
                MaxRetryCount);
        }
    }

    private void HandleRetryTick(object? sender, EventArgs e)
    {
        if (_disposed || _desktop is not null)
        {
            StopRetryTimer();
            return;
        }

        if (_retryCount >= MaxRetryCount)
        {
            StopRetryTimer();
            return;
        }

        Attach();
    }

    private void StopRetryTimer()
    {
        if (_retryTimer is not { } timer) return;
        _retryTimer = null;
        timer.Tick -= HandleRetryTick;
        timer.Stop();
    }

    private void TrackWindow(Window window)
    {
        if (_disposed || !_trackedWindows.Add(window)) return;
        window.Activated += HandleWindowStateChanged;
        window.Deactivated += HandleWindowStateChanged;
        window.Closed += HandleWindowClosed;
        window.PropertyChanged += HandleWindowPropertyChanged;
    }

    private void UntrackWindow(Window window)
    {
        if (!_trackedWindows.Remove(window)) return;
        try
        {
            window.Activated -= HandleWindowStateChanged;
            window.Deactivated -= HandleWindowStateChanged;
            window.Closed -= HandleWindowClosed;
            window.PropertyChanged -= HandleWindowPropertyChanged;
        }
        catch
        {
            // Ignore teardown failures during process shutdown.
        }
    }

    private void HandleWindowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed) return;

        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var window in _trackedWindows.ToArray())
            {
                UntrackWindow(window);
            }

            if (_desktop is not null)
            {
                foreach (var window in _desktop.Windows)
                {
                    TrackWindow(window);
                }
            }
        }
        else
        {
            if (e.NewItems is not null)
            {
                foreach (var item in e.NewItems)
                {
                    if (item is Window window) TrackWindow(window);
                }
            }

            if (e.OldItems is not null)
            {
                foreach (var item in e.OldItems)
                {
                    if (item is Window window) UntrackWindow(window);
                }
            }
        }

        UpdateFocusedState();
    }

    private void HandleWindowClosed(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            UntrackWindow(window);
            UpdateFocusedState();
        }
    }

    private void HandleWindowStateChanged(object? sender, EventArgs e) => UpdateFocusedState();

    private void HandleWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty)
        {
            UpdateFocusedState();
        }
    }

    private void UpdateFocusedState()
    {
        var focused = false;
        if (_desktop is { } desktop)
        {
            foreach (var window in desktop.Windows)
            {
                if (window is { IsVisible: true, IsActive: true } && window.WindowState != WindowState.Minimized)
                {
                    focused = true;
                    break;
                }
            }
        }

        if (focused == _isFocused) return;

        _isFocused = focused;
        try
        {
            StateChanged?.Invoke();
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "Everywhere focus state observer threw.");
        }
    }
}