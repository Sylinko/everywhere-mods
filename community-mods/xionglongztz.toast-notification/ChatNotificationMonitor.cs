using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Messaging;
using Everywhere.Chat;
using Everywhere.Chat.Permissions;
using Everywhere.Chat.Plugins;
using Everywhere.I18N;
using Everywhere.Messages;
using Microsoft.Extensions.Logging;

namespace xionglongztz.ToastNotification;

/// <summary>
/// 监听当前会话的执行状态：
/// <list type="bullet">
/// <item>回答生成完成（<see cref="ChatContext.IsBusy"/> 从 true 变为 false）时发送完成通知；</item>
/// <item>出现等待用户审批的操作（<see cref="ChatPluginUserInterfaceConsentRequestItem"/>）时发送带“允许/拒绝”按钮的通知；</item>
/// <item>出现等待用户回答的问题（<see cref="ChatPluginUserInterfaceAskQuestionItem"/>）时发送提醒通知。</item>
/// </list>
/// 仅当 Everywhere 的任意窗口都不在焦点时（或按设置）才弹出通知。
/// </summary>
internal sealed class ChatNotificationMonitor : IDisposable
{
    private const int ResponseSummaryLength = 180;
    private const int QuestionSummaryLength = 200;

    /// <summary>审批通知正文中“说明文字”的最大长度（超出部分以省略号截断）。</summary>
    private const int ApprovalDescriptionLength = 80;

    private readonly IChatContextManager _contextManager;
    private readonly EverywhereFocusWatcher _focusWatcher;
    private readonly ToastNotificationService _toast;
    private readonly ToastNotificationSettings _settings;
    private readonly ILogger _logger;

    private readonly Dictionary<ChatPluginUserInterfaceItem, IDisposable> _itemToasts = new();
    private RootChatContext? _current;
    private INotifyCollectionChanged? _items;
    private bool _wasBusy;
    private bool _disposed;

    public ChatNotificationMonitor(
        IChatContextManager contextManager,
        EverywhereFocusWatcher focusWatcher,
        ToastNotificationService toast,
        ToastNotificationSettings settings,
        ILogger logger)
    {
        _contextManager = contextManager;
        _focusWatcher = focusWatcher;
        _toast = toast;
        _settings = settings;
        _logger = logger;
    }

    public void Start()
    {
        _contextManager.PropertyChanged += HandleManagerPropertyChanged;
        RunOnUiThread(BindCurrent);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // Event unsubscription does not touch the dispatcher, so it is safe during process exit as well.
        try
        {
            _contextManager.PropertyChanged -= HandleManagerPropertyChanged;
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "Failed to detach the chat context manager observer.");
        }

        UnbindCurrent();
    }

    private void RunOnUiThread(Action action)
    {
        if (_disposed) return;

        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(
                () =>
                {
                    if (!_disposed)
                    {
                        action();
                    }
                });
        }
    }

    private void HandleManagerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.PropertyName is not (null or "" or nameof(IChatContextManager.Current) or nameof(IChatContextManager.CurrentMetadata)))
        {
            return;
        }

        RunOnUiThread(BindCurrent);
    }

    private void BindCurrent()
    {
        if (_disposed) return;

        RootChatContext next;
        try
        {
            next = _contextManager.Current;
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "Unable to read the current chat context.");
            return;
        }

        if (ReferenceEquals(next, _current)) return;

        UnbindCurrent();

        _current = next;
        _wasBusy = next.IsBusy;
        next.PropertyChanged += HandleCurrentPropertyChanged;

        if (next.UserInterfaceBroker.ChatPluginUserInterfaceItems is INotifyCollectionChanged observable)
        {
            _items = observable;
            observable.CollectionChanged += HandleItemsChanged;

            // A consent/question request may already be pending when the mod is enabled.
            foreach (var item in next.UserInterfaceBroker.ChatPluginUserInterfaceItems)
            {
                HandleItemAdded(item);
            }
        }
    }

    private void UnbindCurrent()
    {
        var previous = _current;
        _current = null;
        _wasBusy = false;

        if (previous is not null)
        {
            try
            {
                previous.PropertyChanged -= HandleCurrentPropertyChanged;
            }
            catch (Exception exception)
            {
                _logger.LogDebug(exception, "Failed to detach the chat context observer.");
            }
        }

        if (_items is { } items)
        {
            _items = null;
            try
            {
                items.CollectionChanged -= HandleItemsChanged;
            }
            catch (Exception exception)
            {
                _logger.LogDebug(exception, "Failed to detach the plugin UI items observer.");
            }
        }

        ClearItemToasts();
    }

    private void HandleCurrentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.PropertyName is not (null or "" or nameof(ChatContext.IsBusy))) return;
        if (sender is not ChatContext context) return;

        RunOnUiThread(() => EvaluateBusy(context));
    }

    private void EvaluateBusy(ChatContext context)
    {
        if (_disposed || !ReferenceEquals(context, _current)) return;

        if (context.IsBusy)
        {
            _wasBusy = true;
            return;
        }

        if (!_wasBusy) return;
        _wasBusy = false;

        if (_settings.NotifyOnResponseCompleted && ShouldNotifyForBackgroundState())
        {
            NotifyResponseCompleted(context);
        }
    }

    private bool ShouldNotifyForBackgroundState() =>
        !_settings.OnlyWhenEverywhereNotFocused || !_focusWatcher.IsEverywhereFocused;

    private void NotifyResponseCompleted(ChatContext context)
    {
        try
        {
            var data = context.Data;
            if (data.IsDisposed) return;

            var assistant = FindLastAssistantMessage(data);
            if (assistant is null || assistant.IsCanceled) return;

            var summary = PlainText.FromMarkdown(assistant.ToString(), ResponseSummaryLength);
            if (summary.Length == 0)
            {
                var errorText = assistant.ErrorMessageKey?.ToString() ?? assistant.Error?.Message;
                if (string.IsNullOrWhiteSpace(errorText)) return;
                summary = PlainText.Truncate(PlainText.Collapse(errorText), ResponseSummaryLength);
            }

            var topic = data.Metadata.Topic?.Trim();
            if (string.IsNullOrEmpty(topic))
            {
                topic = data.Metadata.ActualTopic;
            }

            var request = new ToastRequest
            {
                Title = string.IsNullOrWhiteSpace(topic) ? null : topic,
                Message = summary,
                Icon = ToastIcon.Everywhere
            };

            _logger.LogInformation("Showing reply-completed notification for \"{Topic}\".", topic);
            _toast.Show(
                request,
                result =>
                {
                    if (result.IsActivated)
                    {
                        RunOnUiThread(OpenChatWindow);
                    }
                });
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Failed to build the response-completed notification.");
        }
    }

    private static AssistantChatMessage? FindLastAssistantMessage(ChatData data)
    {
        var nodes = data.SelectedNodes;
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            var node = nodes[i];
            if (!node.IsMessageLoaded) continue;

            ChatMessage message;
            try
            {
                message = node.Message;
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            switch (message)
            {
                case AssistantChatMessage assistant:
                    return assistant;
                case UserChatMessage:
                    return null;
            }
        }

        return null;
    }

    private void HandleItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed) return;

        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                if (e.NewItems is not null)
                {
                    foreach (var item in e.NewItems.OfType<ChatPluginUserInterfaceItem>())
                    {
                        HandleItemAdded(item);
                    }
                }

                break;

            case NotifyCollectionChangedAction.Remove:
                if (e.OldItems is not null)
                {
                    foreach (var item in e.OldItems.OfType<ChatPluginUserInterfaceItem>())
                    {
                        HandleItemRemoved(item);
                    }
                }

                break;

            case NotifyCollectionChangedAction.Reset:
                ClearItemToasts();
                if (_current is { } current &&
                    current.UserInterfaceBroker.ChatPluginUserInterfaceItems is { } items)
                {
                    foreach (var item in items)
                    {
                        HandleItemAdded(item);
                    }
                }

                break;
        }
    }

    private void HandleItemAdded(ChatPluginUserInterfaceItem item)
    {
        if (_disposed || _itemToasts.ContainsKey(item)) return;

        switch (item)
        {
            case ChatPluginUserInterfaceConsentRequestItem consent:
                ShowConsentToast(consent);
                break;

            case ChatPluginUserInterfaceAskQuestionItem question:
                ShowQuestionToast(question);
                break;
        }
    }

    private void HandleItemRemoved(ChatPluginUserInterfaceItem item)
    {
        if (!_itemToasts.Remove(item, out var handle)) return;
        try
        {
            handle.Dispose();
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "Failed to withdraw an item notification.");
        }
    }

    private void ClearItemToasts()
    {
        if (_itemToasts.Count == 0) return;

        var handles = _itemToasts.Values.ToArray();
        _itemToasts.Clear();
        foreach (var handle in handles)
        {
            try
            {
                handle.Dispose();
            }
            catch
            {
                // Ignore teardown failures.
            }
        }
    }

    private void ShowConsentToast(ChatPluginUserInterfaceConsentRequestItem consent)
    {
        if (!_settings.NotifyOnApprovalRequired || !ShouldNotifyForBackgroundState()) return;

        // 正文：助手/应用提供的说明（尽可能完整），第二行提示点击查看详情。
        var description = DisplayBlockText.ExtractDescription(consent.DisplayBlock);
        if (description.Length == 0)
        {
            description = ResolveKey(consent.HeaderKey);
        }

        if (description.Length == 0)
        {
            description = LocaleKey.ToastNotification_Approval_UnknownAction.I18N();
        }

        description = PlainText.Truncate(description, ApprovalDescriptionLength);
        var logSummary = Format(LocaleKey.ToastNotification_Approval_Wants, description);

        List<string> lines =
        [
            logSummary,
            LocaleKey.ToastNotification_Approval_ViewDetails.I18N()
        ];

        var request = new ToastRequest
        {
            Title = LocaleKey.ToastNotification_Approval_Title.I18N(),
            Message = string.Join('\n', lines),
            Icon = ToastIcon.Warning,
            Duration = ToastDuration.Long,
            Actions =
            [
                new ToastAction(LocaleKey.ToastNotification_Approval_Allow.I18N(), "allow")
                {
                    Style = ToastButtonStyle.Success
                },
                new ToastAction(LocaleKey.ToastNotification_Approval_Deny.I18N(), "deny")
                {
                    Style = ToastButtonStyle.Critical
                }
            ]
        };

        var handle = _toast.Show(
            request,
            result =>
            {
                if (result.Kind != ToastResultKind.Activated) return;

                var argument = result.Action?.Arguments;
                RunOnUiThread(
                    () =>
                    {
                        switch (argument)
                        {
                            case "allow":
                                consent.Command.Execute(ConsentDecision.AllowOnce);
                                break;
                            case "deny":
                                consent.Command.Execute(ConsentDecision.Deny());
                                break;
                            default:
                                OpenChatWindow();
                                break;
                        }
                    });
            });

        _logger.LogInformation("Showing approval notification: {Summary}", logSummary);
        _itemToasts[consent] = handle;
    }

    private void ShowQuestionToast(ChatPluginUserInterfaceAskQuestionItem questionItem)
    {
        if (!_settings.NotifyOnUserQuestion || !ShouldNotifyForBackgroundState()) return;

        var text = string.Join(
            '\n',
            questionItem.Questions
                .Select(static question => PlainText.Collapse(question.Question))
                .Where(static question => question.Length > 0));
        text = PlainText.Truncate(text, QuestionSummaryLength);
        if (text.Length == 0) return;

        var request = new ToastRequest
        {
            Title = LocaleKey.ToastNotification_Question_Title.I18N(),
            Message = text,
            Icon = ToastIcon.Question,
            Duration = ToastDuration.Long
        };

        var handle = _toast.Show(
            request,
            result =>
            {
                if (result.IsActivated)
                {
                    RunOnUiThread(OpenChatWindow);
                }
            });

        _logger.LogInformation("Showing question notification.");
        _itemToasts[questionItem] = handle;
    }

    private static string ResolveKey(IDynamicLocaleKey? key)
    {
        if (key is null) return string.Empty;
        try
        {
            return PlainText.Collapse(key.ToString());
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string Format(string key, params object[] args)
    {
        var template = key.I18N();
        try
        {
            return string.Format(template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    private void OpenChatWindow()
    {
        try
        {
            WeakReferenceMessenger.Default.Send<ApplicationMessage>(new ShowWindowMessage(ShowWindowMessage.ChatWindow));
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "Failed to bring the chat window to the foreground.");
        }
    }
}