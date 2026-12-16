using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.Collections.Specialized;
using Everywhere.Views;
using Microsoft.Extensions.Logging;

namespace xionglongztz.ChatTitleBar;

/// <summary>
/// 聊天窗口标题栏按钮的注册入口（面向其它模组的公共 API）。
/// </summary>
/// <remarks>
/// <para>
/// 用法：在消费模组的 <c>InitializeAsync</c> 中于 UI 线程创建按钮并注册，把返回的 token 交给
/// <c>IModContext.Register(...)</c> 以便模组卸载时自动撤销：
/// </para>
/// <code>
/// await Dispatcher.UIThread.InvokeAsync(() =>
/// {
///     context.Register(ChatWindowTitleBar.Register(new MyButton()));
/// });
/// </code>
/// <para>
/// 按钮按注册顺序从左到右排列；所有扩展按钮都位于宿主内置按钮（更新、临时会话、历史、新建、置顶、关闭）的左侧。
/// </para>
/// </remarks>
public static class ChatWindowTitleBar
{
    private static readonly Lock Gate = new();
    private static readonly List<Registration> Registrations = [];
    private static TitleBarAttachment? _attachment;
    private static Action? _windowObserver;
    private static bool _isRetired;

    /// <summary>
    /// 获取聊天窗口标题栏是否已经就绪并可以显示按钮。
    /// </summary>
    public static bool IsAvailable
    {
        get
        {
            lock (Gate)
            {
                return _attachment is not null;
            }
        }
    }

    /// <summary>
    /// 获取当前已注册的按钮数量。
    /// </summary>
    public static int Count
    {
        get
        {
            lock (Gate)
            {
                return Registrations.Count;
            }
        }
    }

    /// <summary>
    /// 把一个标题栏按钮注册到聊天窗口标题栏右上角。
    /// </summary>
    /// <param name="button">要注册的按钮实例；同一个实例不能重复注册。</param>
    /// <returns>
    /// 撤销注册的 token。请把它交给 <c>IModContext.Register(...)</c>（推荐，异步销毁会等待 UI 线程完成移除），
    /// 或在确认处于 UI 线程时自行同步释放。
    /// </returns>
    public static IDisposable Register(ChatWindowTitleBarButton button)
    {
        ArgumentNullException.ThrowIfNull(button);
        if (!Dispatcher.UIThread.CheckAccess())
        {
            throw new InvalidOperationException(
                "ChatWindowTitleBar.Register must be called on the UI thread. " +
                "Create the button and call Register inside Dispatcher.UIThread.InvokeAsync(...).");
        }

        if (string.IsNullOrWhiteSpace(button.Id))
        {
            throw new ArgumentException("Button Id must be a non-empty string.", nameof(button));
        }

        var registration = new Registration(button);
        TitleBarAttachment? attachment;
        lock (Gate)
        {
            if (_isRetired && _attachment is null)
            {
                throw new InvalidOperationException("The chat title bar API has been unloaded.");
            }

            if (Registrations.Any(existing => ReferenceEquals(existing.Button, button)))
            {
                throw new ArgumentException("The same button instance is already registered.", nameof(button));
            }

            Registrations.Add(registration);
            attachment = _attachment;
        }

        if (attachment is null)
        {
            // 标题栏尚未就绪：先入队，Attach 时会补挂到界面。
            return registration;
        }

        attachment.Add(button);

        return registration;
    }

    /// <summary>
    /// 查找聊天窗口并把扩展按钮容器挂到它的标题栏上；如果聊天窗口尚未显示，
    /// 则等待它第一次显示时自动挂载。必须在 UI 线程调用。
    /// </summary>
    /// <remarks>
    /// 这里刻意不通过 <c>context.Services</c> 解析宿主的 <see cref="ChatWindow"/> 单例：
    /// 在模组的激活作用域中解析宿主单例，会让该单例与模组的可收集 AssemblyLoadContext 绑定，
    /// 导致模组热卸载时无法回收。改为从 Avalonia 桌面生命周期的窗口列表中按类型查找，
    /// 只使用公开的 Avalonia API。
    /// </remarks>
    internal static bool Attach(ILogger logger)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            throw new InvalidOperationException("Attach must be called on the UI thread.");
        }

        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            logger.LogError("Cannot find the chat window: the desktop application lifetime is unavailable.");
            return false;
        }

        if (FindChatWindow(desktop) is { } existingWindow)
        {
            var attached = TryAttach(existingWindow, logger);
            if (attached) logger.LogInformation("Chat title bar extension point is ready.");
            return attached;
        }

        if (desktop.Windows is not INotifyCollectionChanged windowCollection)
        {
            logger.LogError("Cannot find the chat window: the desktop window list is not observable.");
            return false;
        }

        // 聊天窗口在启动时只是预加载（已构造、尚未 Show），第一次显示时才会加入桌面窗口列表。
        NotifyCollectionChangedEventHandler handler = null!;
        handler = (_, args) =>
        {
            if (args.NewItems is null) return;
            foreach (var item in args.NewItems)
            {
                if (item is not ChatWindow window) continue;

                windowCollection.CollectionChanged -= handler;
                lock (Gate)
                {
                    _windowObserver = null;
                }

                if (TryAttach(window, logger))
                {
                    logger.LogInformation("Chat title bar extension point is ready.");
                }
                else
                {
                    logger.LogError(
                        "Chat title bar buttons cannot be shown because the expected title bar layout was not found. " +
                        "This mod may be incompatible with the current Everywhere version.");
                }

                break;
            }
        };

        windowCollection.CollectionChanged += handler;
        lock (Gate)
        {
            _windowObserver = () => windowCollection.CollectionChanged -= handler;
        }

        logger.LogInformation("Waiting for the chat window to be shown before attaching title bar buttons.");
        return true;
    }

    private static ChatWindow? FindChatWindow(IClassicDesktopStyleApplicationLifetime desktop)
    {
        foreach (var window in desktop.Windows)
        {
            if (window is ChatWindow chatWindow) return chatWindow;
        }

        return null;
    }

    /// <summary>
    /// 把扩展按钮容器挂到聊天窗口标题栏上。必须在 UI 线程调用。
    /// </summary>
    private static bool TryAttach(ChatWindow window, ILogger logger)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            throw new InvalidOperationException("TryAttach must be called on the UI thread.");
        }

        // 宿主标题栏结构（ChatWindow.axaml）：
        // ShadWindow.TitleBarContent
        // └─ Border#TitleBarBorder
        //    └─ DockPanel (LastChildFill)
        //       ├─ Evy (Dock=Left)
        //       ├─ StackPanel (Dock=Right)   ← 内置按钮组
        //       └─ TextBlock (标题，占满剩余宽度并自动省略)
        if (window.TitleBarContent is not Border { Child: DockPanel dockPanel })
        {
            logger.LogError("Chat title bar layout was not found (TitleBarContent is not the expected Border/DockPanel).");
            return false;
        }

        StackPanel? hostPanel = null;
        foreach (var child in dockPanel.Children)
        {
            if (child is StackPanel stackPanel && DockPanel.GetDock(stackPanel) == Dock.Right)
            {
                hostPanel = stackPanel;
                break;
            }
        }

        if (hostPanel is null)
        {
            logger.LogError("Chat title bar layout was not found (right-docked button StackPanel is missing).");
            return false;
        }

        var container = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2
        };

        // Windows/Linux 下标题栏为 LTR：插到按钮组索引 0（最左）。
        // macOS 下标题栏整体为 RTL：追加到末尾才是屏幕上最左的位置。
        var leftToRight = hostPanel.FlowDirection == FlowDirection.LeftToRight;
        if (leftToRight)
        {
            hostPanel.Children.Insert(0, container);
        }
        else
        {
            hostPanel.Children.Add(container);
        }

        lock (Gate)
        {
            _attachment = new TitleBarAttachment(hostPanel, container, leftToRight);
            _isRetired = false;
            foreach (var registration in Registrations)
            {
                _attachment.Add(registration.Button);
            }
        }

        return true;
    }

    /// <summary>
    /// 从聊天窗口标题栏移除扩展容器并清空注册表。
    /// </summary>
    internal static void Detach()
    {
        Action? windowObserver;
        TitleBarAttachment? attachment;
        lock (Gate)
        {
            windowObserver = _windowObserver;
            _windowObserver = null;
            attachment = _attachment;
            _attachment = null;
            _isRetired = true;
        }

        windowObserver?.Invoke();

        if (attachment is not null)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                attachment.DetachFromHost();
            }
            else
            {
                Dispatcher.UIThread.Post(attachment.DetachFromHost);
            }
        }

        lock (Gate)
        {
            foreach (var registration in Registrations)
            {
                registration.MarkDetached();
            }

            Registrations.Clear();
        }
    }

    /// <summary>
    /// 进程退出路径：不触碰 UI 线程，只清除托管引用。
    /// </summary>
    internal static void DetachWithoutUi()
    {
        Action? windowObserver;
        lock (Gate)
        {
            windowObserver = _windowObserver;
            _windowObserver = null;
            _attachment = null;
            _isRetired = true;
            foreach (var registration in Registrations)
            {
                registration.MarkDetached();
            }

            Registrations.Clear();
        }

        windowObserver?.Invoke();
    }

    private sealed class TitleBarAttachment(StackPanel hostPanel, StackPanel container, bool leftToRight)
    {
        public void Add(Control button)
        {
            if (container.Children.Contains(button)) return;

            // 容器继承标题栏的 FlowDirection：
            // LTR 时索引 0 在最左，按注册顺序依次追加即为从左到右；
            // RTL 时索引 0 在最右，插入索引 0 可保持“最先注册的在最左”。
            if (leftToRight)
            {
                container.Children.Add(button);
            }
            else
            {
                container.Children.Insert(0, button);
            }
        }

        public void Remove(Control button)
        {
            container.Children.Remove(button);
        }

        public void DetachFromHost()
        {
            container.Children.Clear();
            hostPanel.Children.Remove(container);
        }
    }

    private sealed class Registration(ChatWindowTitleBarButton button) : IDisposable, IAsyncDisposable
    {
        private int _isDisposed;

        public ChatWindowTitleBarButton Button { get; } = button;

        public void MarkDetached() => Interlocked.Exchange(ref _isDisposed, 1);

        /// <summary>
        /// 同步撤销：位于 UI 线程时立即移除；否则把移除工作投递到 UI 线程。
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) != 0) return;

            if (Dispatcher.UIThread.CheckAccess())
            {
                RemoveCore();
            }
            else
            {
                Dispatcher.UIThread.Post(RemoveCore);
            }
        }

        /// <summary>
        /// 异步撤销：等待 UI 线程完成移除（由 <c>IModContext.Register</c> 在热卸载时调用）。
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _isDisposed, 1) != 0) return;

            if (Dispatcher.UIThread.CheckAccess())
            {
                RemoveCore();
            }
            else
            {
                await Dispatcher.UIThread.InvokeAsync(RemoveCore);
            }
        }

        private void RemoveCore()
        {
            TitleBarAttachment? attachment;
            lock (Gate)
            {
                Registrations.Remove(this);
                attachment = _attachment;
            }

            attachment?.Remove(Button);
        }
    }
}