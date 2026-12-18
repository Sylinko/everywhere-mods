using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;
using WinRtToastNotification = Windows.UI.Notifications.ToastNotification;

namespace xionglongztz.ToastNotification.Internal;

/// <summary>
/// 基于 WinRT <see cref="ToastNotificationManager"/>（ToastGeneric 模板，Windows 10 1809+ 的“较新 Toast API”）
/// 的通知后端。与宿主 <c>NativeHelper.ShowDesktopNotificationAsync</c> 使用相同的 AppUserModelID，
/// 通知会归组到 Everywhere 应用下。
/// </summary>
internal sealed class WindowsToastBackend : IToastBackend
{
    private const string Aumid = "com.Sylinko.Everywhere";
    private const string NotificationGroup = "everywhere.mod.toast";
    private const string AppDisplayName = "Everywhere";

    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private bool _disposed;

    public bool IsAvailable
    {
        get
        {
            lock (_gate)
            {
                return !_disposed;
            }
        }
    }

    public WindowsToastBackend(ILogger logger)
    {
        _logger = logger;
        EnsureAumidRegistered();
    }

    public void Show(ToastPresentation presentation, Action<ToastResult> onCompleted)
    {
        WinRtToastNotification toast;
        Session session;
        try
        {
            var xmlDocument = new XmlDocument();
            xmlDocument.LoadXml(ToastXmlBuilder.Build(presentation));

            toast = new WinRtToastNotification(xmlDocument)
            {
                Tag = presentation.Tag,
                Group = NotificationGroup
            };
            if (presentation.ExpirationTime is { } expiration)
            {
                toast.ExpirationTime = expiration;
            }

            session = new Session(this, presentation, toast, onCompleted);
            toast.Activated += session.HandleActivated;
            toast.Dismissed += session.HandleDismissed;
            toast.Failed += session.HandleFailed;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Failed to create the toast notification.");
            InvokeSafely(onCompleted, new ToastResult(ToastResultKind.Failed));
            return;
        }

        Session? replaced = null;
        lock (_gate)
        {
            if (_disposed)
            {
                InvokeSafely(onCompleted, new ToastResult(ToastResultKind.Unavailable));
                return;
            }

            if (_sessions.Remove(presentation.Tag, out var existing))
            {
                replaced = existing;
            }

            _sessions[presentation.Tag] = session;
        }

        replaced?.CompleteFromOwner();

        try
        {
            ToastNotificationManager.CreateToastNotifier(Aumid).Show(toast);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Failed to show the toast notification (toasts may be disabled by system settings).");
            session.Complete(new ToastResult(ToastResultKind.Failed), removeFromHistory: false);
        }
    }

    public void Remove(string tag)
    {
        Session? session = null;
        lock (_gate)
        {
            if (_sessions.Remove(tag, out var existing))
            {
                session = existing;
            }
        }

        session?.CompleteFromOwner();
        RemoveFromHistory(tag);
    }

    public void Dispose()
    {
        List<Session> sessions;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            sessions = [.. _sessions.Values];
            _sessions.Clear();
        }

        foreach (var session in sessions)
        {
            session.CompleteFromOwner();
            RemoveFromHistory(session.Tag);
        }
    }

    private void OnSessionCompleted(Session session)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(session.Tag, out var current) && ReferenceEquals(current, session))
            {
                _sessions.Remove(session.Tag);
            }
        }
    }

    private void RemoveFromHistory(string tag)
    {
        try
        {
            ToastNotificationManager.History.Remove(tag, NotificationGroup, Aumid);
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "Failed to remove toast {Tag} from the notification center.", tag);
        }
    }

    private void EnsureAumidRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + Aumid);
            key.SetValue("DisplayName", AppDisplayName);
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Everywhere.ico");
            if (File.Exists(iconPath))
            {
                key.SetValue("IconUri", iconPath);
            }
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "Failed to register the toast AppUserModelId.");
        }
    }

    private static string? TryGetArgument(object? args)
    {
        switch (args)
        {
            case null:
                return null;
            case string text:
                return text;
        }

        try
        {
            var type = args.GetType();
            // Windows.UI.Notifications.ToastActivatedEventArgs exposes "Arguments";
            // Windows.ApplicationModel.Activation.ToastNotificationActivatedEventArgs exposes "Argument".
            foreach (var name in new[] { "Argument", "Arguments" })
            {
                var property = type.GetProperty(name);
                if (property?.GetValue(args) is string value)
                {
                    return value;
                }
            }

            foreach (var contract in type.GetInterfaces())
            {
                foreach (var name in new[] { "Argument", "Arguments" })
                {
                    var contractProperty = contract.GetProperty(name);
                    if (contractProperty?.GetValue(args) is string contractValue)
                    {
                        return contractValue;
                    }
                }
            }
        }
        catch
        {
            // Activation arguments are optional; ignore projection failures.
        }

        return null;
    }

    private void InvokeSafely(Action<ToastResult> callback, ToastResult result)
    {
        try
        {
            callback(result);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Toast completion callback threw.");
        }
    }

    private sealed class Session
    {
        private readonly WindowsToastBackend _owner;
        private readonly ToastPresentation _presentation;
        private readonly WinRtToastNotification _toast;
        private readonly Action<ToastResult> _onCompleted;
        private int _completed;

        public string Tag => _presentation.Tag;

        public Session(WindowsToastBackend owner, ToastPresentation presentation, WinRtToastNotification toast, Action<ToastResult> onCompleted)
        {
            _owner = owner;
            _presentation = presentation;
            _toast = toast;
            _onCompleted = onCompleted;
        }

        public void HandleActivated(WinRtToastNotification sender, object args)
        {
            var argument = TryGetArgument(args);
            ToastResult result;
            if (ToastXmlBuilder.TryParseArgument(argument, _presentation.Id, out var actionIndex) &&
                actionIndex >= 0 &&
                actionIndex < _presentation.Actions.Count)
            {
                result = new ToastResult(ToastResultKind.Activated, _presentation.Actions[actionIndex]);
            }
            else
            {
                result = new ToastResult(ToastResultKind.Activated);
            }

            Complete(result, removeFromHistory: false);
        }

        public void HandleDismissed(WinRtToastNotification sender, ToastDismissedEventArgs args)
        {
            ToastResultKind kind;
            try
            {
                kind = args.Reason == ToastDismissalReason.TimedOut ?
                    ToastResultKind.TimedOut :
                    ToastResultKind.Dismissed;
            }
            catch
            {
                kind = ToastResultKind.Dismissed;
            }

            Complete(new ToastResult(kind), removeFromHistory: false);
        }

        public void HandleFailed(WinRtToastNotification sender, ToastFailedEventArgs args)
        {
            _owner._logger.LogWarning("Windows reported that the toast notification failed (HRESULT 0x{ErrorCode:X8}).", args.ErrorCode);
            Complete(new ToastResult(ToastResultKind.Failed), removeFromHistory: false);
        }

        /// <summary>
        /// 由后端（替换、撤销、释放）主动结束该会话。
        /// </summary>
        public void CompleteFromOwner() => Complete(new ToastResult(ToastResultKind.Dismissed), removeFromHistory: false);

        public void Complete(ToastResult result, bool removeFromHistory)
        {
            if (Interlocked.Exchange(ref _completed, 1) != 0)
            {
                return;
            }

            try
            {
                _toast.Activated -= HandleActivated;
                _toast.Dismissed -= HandleDismissed;
                _toast.Failed -= HandleFailed;
            }
            catch
            {
                // Ignore teardown failures.
            }

            _owner.OnSessionCompleted(this);
            if (removeFromHistory)
            {
                _owner.RemoveFromHistory(Tag);
            }

            _owner.InvokeSafely(_onCompleted, result);
        }
    }
}