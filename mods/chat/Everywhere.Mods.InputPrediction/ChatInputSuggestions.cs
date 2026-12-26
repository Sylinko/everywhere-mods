using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Everywhere.Chat;
using Everywhere.I18N;
using Everywhere.Interop;
using Everywhere.Views;
using ShadUI.Extensions;

namespace Everywhere.Mods.InputPrediction;

/// <summary>
/// Keeps predictions on the UI thread independently of the single visible editor. Only the
/// selected chat is observed; cached suggestions retain identities and text, not chats or views.
/// </summary>
internal sealed class ChatInputSuggestions : IDisposable
{
    private const int MaxCachedPredictions = 128;

    private readonly IChatContextManager _manager;
    private readonly IWindowHelper _windowHelper;
    private readonly ChatWindow _window;
    private readonly ChatInputArea _input;
    private readonly OrderedDictionary<PredictionKey, string> _predictions = [];
    private readonly Dictionary<PredictionKey, CancellationTokenSource> _pending = [];
    private RootChatContext _current;
    private ChatTextEditor? _editor;
    private (PredictionKey Key, IChatTextCompositionSession Session)? _preview;

    public ChatInputSuggestions(
        IChatContextManager manager,
        IWindowHelper windowHelper,
        ChatWindow window,
        ChatInputArea input)
    {
        _manager = manager;
        _windowHelper = windowHelper;
        _window = window;
        _input = input;
        _current = manager.Current;

        _manager.PropertyChanged += HandleNavigation;
        _window.PropertyChanged += HandleWindowChanged;
        _input.TemplateApplied += HandleTemplateApplied;
        _input.AddHandler(TextBox.PastingFromClipboardEvent, HandleUserInput, RoutingStrategies.Bubble, true);
        ObserveChat();
        SetEditor(_input.TextEditor);
    }

    public bool TryStart(ChatTurnCompletion turn, CancellationTokenSource request)
    {
        var chat = turn.Context;
        if (request.IsCancellationRequested ||
            !ReferenceEquals(turn.AssistantNode, chat.Data.ContinuationTarget) ||
            !CanPredict(chat) ||
            ReferenceEquals(chat, _current) && _editor?.IsComposing == true)
        {
            return false;
        }

        var key = new PredictionKey(chat.Input.ChatId, turn.AssistantNode.Id);
        return !_predictions.ContainsKey(key) && _pending.TryAdd(key, request);
    }

    public void Finish(ChatTurnCompletion turn, CancellationTokenSource request, string? prediction)
    {
        var chat = turn.Context;
        var key = new PredictionKey(chat.Input.ChatId, turn.AssistantNode.Id);
        if (!_pending.TryGetValue(key, out var pending) || !ReferenceEquals(pending, request))
        {
            return;
        }

        _pending.Remove(key);
        if (request.IsCancellationRequested || prediction is null ||
            !ReferenceEquals(turn.AssistantNode, chat.Data.ContinuationTarget) || !CanPredict(chat))
        {
            return;
        }

        _predictions.Add(key, prediction);
        if (_predictions.Count > MaxCachedPredictions)
        {
            _predictions.RemoveAt(0);
        }

        RefreshPreview();
    }

    private static bool CanPredict(RootChatContext chat)
    {
        return chat is
        {
            Data: { IsDisposed: false, Metadata.IsArchived: false }, IsBusy: false, Input.HasContent: false,
            PendingInputs: { HasPendingTurnWork: false, WaitingCount: 0 }
        };
    }

    private PredictionKey? GetCurrentKey()
    {
        return _current.Data.ContinuationTarget is { } assistant ? new PredictionKey(_current.Input.ChatId, assistant.Id) : null;
    }

    private bool CanShow(ChatTextEditor editor)
    {
        return CanPredict(_current) &&
            !_manager.CaptureNavigationSnapshot().WasSwitching &&
            _window.WindowState != WindowState.Minimized &&
            _windowHelper.GetEffectiveVisible(_window) &&
            editor is { IsLoaded: true, Template: not null } and { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, IsComposing: false } &&
            string.IsNullOrEmpty(editor.Text);
    }

    private void RefreshPreview()
    {
        if (_editor is not { } editor ||
            GetCurrentKey() is not { } key ||
            !_predictions.TryGetValue(key, out var prediction) ||
            !CanShow(editor))
        {
            HidePreview();
            return;
        }

        if (_preview?.Key == key)
        {
            return;
        }

        HidePreview();
        var options = new ChatTextCompositionOptions { Mode = ChatTextCompositionMode.DismissOnInput };
        if (!editor.TryBeginComposition(options, out var composition))
        {
            return;
        }

        _preview = (key, composition);
        composition.Ended += HandleCompositionEnded;
        composition.KeyDown += HandleKeyDown;
        composition.SetPreview(
            new CompositionTextRun(
                prediction,
                properties =>
                {
                    var muted = editor.FindResource(editor.ActualThemeVariant, "MutedColor");
                    if (muted is Color color)
                    {
                        properties.SetForegroundBrush(new ImmutableSolidColorBrush(color));
                    }
                    else if (muted is IBrush brush)
                    {
                        properties.SetForegroundBrush(brush);
                    }
                }),
            new CompositionControlRun(CreateAcceptBadge()));
    }

    private void HandleKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Tab || e.KeyModifiers != KeyModifiers.None || _preview is not { } preview)
        {
            return;
        }

        if (preview.Key != GetCurrentKey() || _editor is not { } editor || !CanShow(editor))
        {
            HidePreview();
            return;
        }

        preview.Session.Commit(_predictions[preview.Key]);
        e.Handled = true;
    }

    private static Border CreateAcceptBadge()
    {
        var label = new TextBlock
        {
            [!TextBlock.FontSizeProperty] = new DynamicResourceExtension("FontSizeS"),
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("SecondaryForegroundColor")
        };
        label.Bind(TextBlock.TextProperty, new DynamicLocaleKey(LocaleKey.InputPrediction_AcceptHint));

        return new Border
        {
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 0, 0),
            Padding = new Thickness(5, 0),
            BorderThickness = new Thickness(1),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("BorderColor"),
            [!Border.BackgroundProperty] = new DynamicResourceExtension("SecondaryColor"),
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension("SmCornerRadius"),
            Child = label
        };
    }

    private void ObserveChat()
    {
        _current.Input.Changed += HandleUserInput;
        _current.PropertyChanged += HandleTurnStateChanged;
    }

    private void StopObservingChat()
    {
        _current.Input.Changed -= HandleUserInput;
        _current.PropertyChanged -= HandleTurnStateChanged;
        HidePreview();
    }

    private void HandleNavigation(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IChatContextManager.Current))
        {
            return;
        }

        StopObservingChat();
        _current = _manager.Current;
        ObserveChat();

        // Current is published before the switch completes and before the draft bindings settle.
        Dispatcher.UIThread.Post(RefreshPreview, DispatcherPriority.Loaded);
    }

    private void HandleTurnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Branch changes also raise IsBusy, even between two idle branches.
        if (e.PropertyName == nameof(ChatContext.IsBusy))
        {
            Dispatcher.UIThread.PostOnDemand(RefreshPreview);
        }
    }

    private void HandleWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Visual.IsVisibleProperty || e.Property == Window.WindowStateProperty)
        {
            Dispatcher.UIThread.Post(RefreshPreview, DispatcherPriority.Loaded);
        }
    }

    private void HandleTemplateApplied(object? sender, EventArgs e)
    {
        SetEditor(_input.TextEditor);
    }

    private void SetEditor(ChatTextEditor? editor)
    {
        if (_editor is not null)
        {
            _editor.PreeditChanged -= HandleUserInput;
            _editor.PropertyChanged -= HandleEditorChanged;
            _editor.TemplateApplied -= HandleEditorReady;
            _editor.Loaded -= HandleEditorReady;
            HidePreview();
        }

        _editor = editor;
        if (editor is not null)
        {
            editor.PreeditChanged += HandleUserInput;
            editor.PropertyChanged += HandleEditorChanged;
            editor.TemplateApplied += HandleEditorReady;
            editor.Loaded += HandleEditorReady;
        }
    }

    private void HandleEditorReady(object? sender, EventArgs e)
    {
        // Retemplating can replace the inner text area without reloading the editor. Let the
        // editor restore its caret first, then recheck the current editor, chat and prediction.
        if (_editor?.IsLoaded == true)
        {
            Dispatcher.UIThread.Post(RefreshPreview, DispatcherPriority.Loaded);
        }
    }

    private void HandleEditorChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == ChatTextEditor.IsComposingProperty && _editor?.IsComposing == true)
        {
            DiscardCurrentPrediction();
        }
    }

    private void HandleUserInput(object? sender, EventArgs e) => DiscardCurrentPrediction();

    private void DiscardCurrentPrediction()
    {
        HidePreview();
        if (GetCurrentKey() is not { } key)
        {
            return;
        }

        _predictions.Remove(key);
        if (_pending.Remove(key, out var request) && !request.IsCancellationRequested)
        {
            request.Cancel();
        }
    }

    private void HandleCompositionEnded(object? sender, ChatTextCompositionEndedEventArgs e)
    {
        if (_preview is not { } preview || !ReferenceEquals(sender, preview.Session))
        {
            return;
        }

        _preview = null;

        // Replacing the template or binding another chat's draft can end a preview without
        // user input, even before the corresponding TemplateApplied or Current notification.
        if (e.Reason != ChatTextCompositionEndReason.Detached && ReferenceEquals(_current, _manager.Current))
        {
            _predictions.Remove(preview.Key);
        }
    }

    // Navigation removes the visual only. User dismissal, in contrast, consumes the prediction.
    private void HidePreview()
    {
        if (_preview is not { } preview)
        {
            return;
        }

        _preview = null;
        preview.Session.Ended -= HandleCompositionEnded;
        preview.Session.KeyDown -= HandleKeyDown;
        preview.Session.Dispose();
    }

    public void Dispose()
    {
        _manager.PropertyChanged -= HandleNavigation;
        _window.PropertyChanged -= HandleWindowChanged;
        _input.TemplateApplied -= HandleTemplateApplied;
        _input.RemoveHandler(TextBox.PastingFromClipboardEvent, HandleUserInput);
        StopObservingChat();
        SetEditor(null);
        _pending.Clear();
        _predictions.Clear();
    }

    private readonly record struct PredictionKey(Guid ChatId, Guid AssistantId);
}
