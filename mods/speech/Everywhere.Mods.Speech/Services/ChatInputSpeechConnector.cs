using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Everywhere.Extensions;
using Everywhere.I18N;
using Everywhere.Interop;
using Everywhere.Messages;
using Everywhere.Mods.Speech.Abstractions;
using Everywhere.Mods.Speech.Configuration;
using Everywhere.Mods.Speech.Views;
using Everywhere.Views;
using Everywhere.Views.Pages;
using Microsoft.Extensions.Logging;
using ShadUI;
using Tabler.Avalonia;

namespace Everywhere.Mods.Speech.Services;

/// <summary>
/// Reversibly injects speech recognition buttons, inline composition handling, and window-scoped shortcuts
/// into loaded <see cref="ChatInputArea"/> and <see cref="TextSelectionToolbar"/> controls.
/// </summary>
internal sealed class ChatInputSpeechConnector : IAsyncDisposable
{
    private const KeyModifiers RelevantModifiers =
        KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Alt | KeyModifiers.Meta;

    private const int HoldActivationThresholdMs = 300;

    private readonly SpeechRecognitionService _service;
    private readonly SpeechSettings _settings;
    private readonly ILogger<ChatInputSpeechConnector> _logger;
    private readonly List<IDisposable> _classSubscriptions = [];
    private readonly Dictionary<ChatInputArea, AttachedChatInput> _chatInputs = new();
    private readonly Dictionary<TextSelectionToolbar, AttachedToolbar> _toolbars = new();
    private readonly Dictionary<DockPanel, AttachedToolbarDock> _toolbarDocks = new();

    private ActiveUiSession? _activeUiSession;
    private Key? _heldShortcutKey;
    private bool _isShortcutPressed;
    private long _heldPressTimestamp;
    private bool _isDisposed;

    public ChatInputSpeechConnector(
        SpeechRecognitionService service,
        SpeechSettings settings,
        ILogger<ChatInputSpeechConnector> logger)
    {
        _service = service;
        _settings = settings;
        _logger = logger;

        _service.PropertyChanged += HandleServicePropertyChanged;
        _settings.PropertyChanged += HandleSettingsPropertyChanged;

        if (Application.Current is not null)
        {
            RunOnUI(() =>
            {
                if (_isDisposed) return;

                _classSubscriptions.Add(Control.LoadedEvent.AddClassHandler<ChatInputArea>(HandleChatInputLoaded));
                _classSubscriptions.Add(Control.LoadedEvent.AddClassHandler<TextSelectionToolbar>(HandleToolbarLoaded));
                _classSubscriptions.Add(Control.LoadedEvent.AddClassHandler<DockPanel>(HandleDockPanelLoaded));

                AttachToExistingVisualTrees();
            });
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _service.PropertyChanged -= HandleServicePropertyChanged;
        _settings.PropertyChanged -= HandleSettingsPropertyChanged;

        await _service.CancelSessionAsync().ConfigureAwait(false);

        await RunOnUIAsync(() =>
            {
                DisposeActiveUiSession();

                foreach (var sub in _classSubscriptions)
                {
                    sub.Dispose();
                }

                _classSubscriptions.Clear();

                foreach (var dock in _toolbarDocks.Values.ToArray())
                {
                    dock.Dispose();
                }

                _toolbarDocks.Clear();

                foreach (var toolbar in _toolbars.Values.ToArray())
                {
                    toolbar.Dispose();
                }

                _toolbars.Clear();

                foreach (var area in _chatInputs.Values.ToArray())
                {
                    area.Dispose();
                }

                _chatInputs.Clear();
            })
            .ConfigureAwait(false);
    }

    private void AttachToExistingVisualTrees()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;

        foreach (var window in desktop.Windows)
        {
            foreach (var area in window.GetVisualDescendants().OfType<ChatInputArea>())
            {
                AttachChatInput(area);
            }

            foreach (var toolbar in window.GetVisualDescendants().OfType<TextSelectionToolbar>())
            {
                AttachToolbar(toolbar);
                foreach (var dock in toolbar.GetVisualDescendants().OfType<DockPanel>())
                {
                    if (dock.FindAncestorOfType<ChatInputArea>() is null)
                    {
                        AttachToolbarDock(toolbar, dock);
                    }
                }
            }
        }
    }

    private void HandleChatInputLoaded(ChatInputArea area, RoutedEventArgs e)
    {
        if (!_isDisposed) AttachChatInput(area);
    }

    private void HandleToolbarLoaded(TextSelectionToolbar toolbar, RoutedEventArgs e)
    {
        if (!_isDisposed) AttachToolbar(toolbar);
    }

    private void HandleDockPanelLoaded(DockPanel dockPanel, RoutedEventArgs e)
    {
        if (_isDisposed) return;
        if (dockPanel.FindAncestorOfType<ChatInputArea>() is not null) return;
        if (dockPanel.FindAncestorOfType<TextSelectionToolbar>() is not { } toolbar) return;

        AttachToolbar(toolbar);
        AttachToolbarDock(toolbar, dockPanel);
    }

    private void AttachChatInput(ChatInputArea area)
    {
        if (_chatInputs.ContainsKey(area)) return;

        var isToolbar = area.FindAncestorOfType<TextSelectionToolbar>() is not null;
        var button = new SpeechRecognitionButton
        {
            IsCompact = isToolbar,
            Status = _service.Status,
            AudioLevel = _service.AudioLevel,
            Shortcut = GetShortcut(isToolbar),
            Command = new RelayCommand(() => HandleChatButtonClickedAsync(area).Detach())
        };

        var undoVisual = InjectTrailingButton(area, button);
        var attached = new AttachedChatInput(this, area, button, isToolbar, undoVisual);
        _chatInputs.Add(area, attached);
    }

    private void AttachToolbar(TextSelectionToolbar toolbar)
    {
        if (_toolbars.ContainsKey(toolbar)) return;
        var attached = new AttachedToolbar(this, toolbar);
        _toolbars.Add(toolbar, attached);
    }

    private void AttachToolbarDock(TextSelectionToolbar toolbar, DockPanel dockPanel)
    {
        if (_toolbarDocks.ContainsKey(dockPanel)) return;

        // Avoid modifying unrelated layout DockPanels; the action strip contains at least one left-docked control and ItemsControl.
        if (!dockPanel.Children.OfType<ItemsControl>().Any()) return;

        var button = new Button
        {
            Classes = { "Ghost", "Compact" },
            VerticalAlignment = VerticalAlignment.Center,
            Focusable = false,
            IsVisible = _service.IsAvailable && toolbar.IsFreeformChatEnabled,
            Content = new TablerIcon
            {
                Kind = TablerIconKind.Microphone,
                Size = 15
            }
        };
        ToolTip.SetTip(button, new DynamicLocaleKey(LocaleKey.SpeechRecognitionButton_Toolbar_ToolTip));

        DockPanel.SetDock(button, Dock.Left);
        var insertIndex = Math.Min(1, dockPanel.Children.Count);
        dockPanel.Children.Insert(insertIndex, button);

        var attached = new AttachedToolbarDock(this, toolbar, dockPanel, button);
        _toolbarDocks.Add(dockPanel, attached);
    }

    private static Action InjectTrailingButton(ChatInputArea area, SpeechRecognitionButton button)
    {
        if (area.TrailingContent is StackPanel stackPanel)
        {
            var insertIndex = ResolveTrailingInsertIndex(stackPanel);
            var previousMargin = button.Margin;
            if (stackPanel.Spacing <= 0)
            {
                button.Margin = new Thickness(0, 0, 4, 0);
            }

            stackPanel.Children.Insert(insertIndex, button);
            return () =>
            {
                stackPanel.Children.Remove(button);
                button.Margin = previousMargin;
            };
        }

        if (area.TrailingContent is Control existing)
        {
            area.TrailingContent = null;
            var wrapper = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 4
            };
            wrapper.Children.Add(button);
            wrapper.Children.Add(existing);
            area.TrailingContent = wrapper;

            return () =>
            {
                wrapper.Children.Clear();
                if (ReferenceEquals(area.TrailingContent, wrapper))
                {
                    area.TrailingContent = existing;
                }
            };
        }

        area.TrailingContent = button;
        return () =>
        {
            if (ReferenceEquals(area.TrailingContent, button))
            {
                area.TrailingContent = null;
            }
        };
    }

    private static int ResolveTrailingInsertIndex(StackPanel stackPanel)
    {
        for (var i = 0; i < stackPanel.Children.Count; i++)
        {
            if (IsComposerActionSlot(stackPanel.Children[i]))
            {
                return i;
            }
        }

        return Math.Max(0, stackPanel.Children.Count - 1);
    }

    private static bool IsComposerActionSlot(Control control) =>
        IsComposerPart(control) ||
        control.GetLogicalDescendants().OfType<Control>().Any(IsComposerPart) ||
        control.GetVisualDescendants().OfType<Control>().Any(IsComposerPart);

    private static bool IsComposerPart(Control control) =>
        control.Name is "PART_PrimaryComposerSlot" or "PART_PrimaryComposerButton" or "PART_StopComposerSlot";

    private KeyboardShortcut GetShortcut(bool isToolbar) =>
        isToolbar ? _settings.ToolbarShortcut : _settings.ChatShortcut;

    private async Task HandleChatButtonClickedAsync(ChatInputArea area)
    {
        if (_service.Status == SpeechRecognitionStatus.Recording)
        {
            await StopActiveAsync().ConfigureAwait(false);
            return;
        }

        if (_service.Status == SpeechRecognitionStatus.Standby)
        {
            await StartOnChatInputAsync(area).ConfigureAwait(false);
        }
    }

    private async Task HandleToolbarMicClickedAsync(TextSelectionToolbar toolbar)
    {
        toolbar.EnterFreeformChat();

        var area = await Dispatcher.UIThread.InvokeAsync(
            () => toolbar.GetVisualDescendants().OfType<ChatInputArea>().FirstOrDefault(),
            DispatcherPriority.Loaded);

        if (area is null) return;
        AttachChatInput(area);
        await StartOnChatInputAsync(area).ConfigureAwait(false);
    }

    private async Task StartOnChatInputAsync(ChatInputArea area)
    {
        if (_isDisposed || !_service.IsAvailable) return;

        var editor = area.GetVisualDescendants().OfType<ChatTextEditor>().FirstOrDefault();
        if (editor is null) return;

        DisposeActiveUiSession();

        var composition = editor.BeginComposition();
        var uiSession = new ActiveUiSession(area, composition);
        _activeUiSession = uiSession;

        try
        {
            await _service.StartSessionAsync(
                    partial => UpdateCompositionPreview(uiSession, partial),
                    committed => CommitCompositionText(uiSession, committed),
                    () => ResetComposition(uiSession),
                    ex => HandleRuntimeError(uiSession, ex))
                .ConfigureAwait(true);
        }
        catch (SpeechEngineNotReadyException notReady)
        {
            if (ReferenceEquals(_activeUiSession, uiSession))
            {
                DisposeActiveUiSession();
            }

            await PromptEngineNotReadyAsync(area, notReady).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to start speech recognition session.");
            if (ReferenceEquals(_activeUiSession, uiSession))
            {
                DisposeActiveUiSession();
            }

            ToastManager.Error(
                LocaleKey.SpeechNotReadyDialog_Title.I18N(),
                ex.Message);
        }
    }

    private async Task StopActiveAsync()
    {
        var uiSession = _activeUiSession;
        await _service.StopSessionAsync().ConfigureAwait(true);

        if (uiSession is not null)
        {
            // ReSharper disable once MethodHasAsyncOverload
            RunOnUI(() => FinalizeUiSession(uiSession));
        }
    }

    private void UpdateCompositionPreview(ActiveUiSession uiSession, string partial)
    {
        if (!ReferenceEquals(_activeUiSession, uiSession)) return;
        uiSession.Composition.PreviewText = partial;
    }

    private void CommitCompositionText(ActiveUiSession uiSession, string committed)
    {
        if (!ReferenceEquals(_activeUiSession, uiSession) || string.IsNullOrWhiteSpace(committed)) return;
        uiSession.HasCommittedText = true;
        uiSession.Composition.Commit(committed);
    }

    private void ResetComposition(ActiveUiSession uiSession)
    {
        if (!ReferenceEquals(_activeUiSession, uiSession)) return;
        uiSession.Composition.Reset();
    }

    private void HandleRuntimeError(ActiveUiSession uiSession, Exception ex)
    {
        if (ReferenceEquals(_activeUiSession, uiSession))
        {
            DisposeActiveUiSession();
        }

        if (ex is SpeechEngineNotReadyException notReady)
        {
            PromptEngineNotReadyAsync(uiSession.Area, notReady).Detach();
            return;
        }

        ToastManager.Error(
            LocaleKey.SpeechNotReadyDialog_Title.I18N(),
            LocaleKey.SpeechRecognition_Error_Failed.I18N().Format(ex.Message));
    }

    private void FinalizeUiSession(ActiveUiSession uiSession)
    {
        var shouldAutoSend = _settings.ShouldAutoSend && uiSession.HasCommittedText;
        var area = uiSession.Area;

        if (ReferenceEquals(_activeUiSession, uiSession))
        {
            DisposeActiveUiSession();
        }

        if (shouldAutoSend && area.Command is { } command && !string.IsNullOrWhiteSpace(area.Text))
        {
            if (command.CanExecute(area.Text))
            {
                command.Execute(area.Text);
            }
        }
    }

    private void DisposeActiveUiSession()
    {
        var current = _activeUiSession;
        _activeUiSession = null;
        current?.Composition.Dispose();
    }

    private static async Task PromptEngineNotReadyAsync(Visual anchor, SpeechEngineNotReadyException ex)
    {
        var topLevel = TopLevel.GetTopLevel(anchor);
        var title = ex.TitleKey.ToString() ?? LocaleKey.SpeechNotReadyDialog_Title.I18N();
        var message = ex.MessageKey.ToString() ?? string.Empty;
        if (DialogManager.ResolveHost(topLevel) is null)
        {
            ToastManager.Warning(title, message);
            if (ex.ShouldOpenSettings)
            {
                NavigateToSpeechSettings();
            }

            return;
        }

        var actionText = ex.ActionLabelKey?.ToString() ?? LocaleKey.SpeechNotReadyDialog_OpenSettings.I18N();
        var builder = DialogManager
            .CreateDialog(message, title, topLevel)
            .WithCancelButton(LocaleKey.SpeechNotReadyDialog_Cancel.I18N());

        builder = ex.ShouldOpenSettings ?
            builder.WithPrimaryButton(actionText) :
            builder.WithPrimaryButton(LocaleKey.SpeechNotReadyDialog_Cancel.I18N());

        var result = await builder.ShowAsync().ConfigureAwait(true);
        if (result == DialogResult.Primary && ex.ShouldOpenSettings)
        {
            NavigateToSpeechSettings();
        }
    }

    private static void NavigateToSpeechSettings() =>
        WeakReferenceMessenger.Default.Send<ApplicationMessage>(
            new ShowWindowMessage(
                ShowWindowMessage.MainWindow,
                $"{nameof(SettingsPage)}/{SpeechSettingsCategory.CategoryRouteKey}"));

    private void HandleShortcutKeyDown(KeyEventArgs e, KeyboardShortcut shortcut, Func<Task> startAction)
    {
        if (!MatchesShortcut(e, shortcut) || _isShortcutPressed) return;

        _isShortcutPressed = true;
        e.Handled = true;
        var mode = _settings.ActivationMode;

        if (mode == SpeechRecognitionActivationMode.Toggle)
        {
            if (_service.Status == SpeechRecognitionStatus.Recording)
            {
                StopActiveAsync().Detach();
            }
            else if (_service.Status == SpeechRecognitionStatus.Standby)
            {
                startAction().Detach();
            }

            return;
        }

        if (_service.Status == SpeechRecognitionStatus.Recording)
        {
            _heldShortcutKey = null;
            StopActiveAsync().Detach();
            return;
        }

        if (_service.Status == SpeechRecognitionStatus.Standby)
        {
            _heldShortcutKey = shortcut.Key;
            _heldPressTimestamp = Stopwatch.GetTimestamp();
            startAction().Detach();
        }
    }

    private void HandleShortcutKeyUp(KeyEventArgs e, KeyboardShortcut shortcut)
    {
        if (_heldShortcutKey is null && !_isShortcutPressed) return;
        if (e.Key != shortcut.Key && !IsModifierRelease(e.Key, shortcut.Modifiers)) return;

        _isShortcutPressed = false;
        if (_heldShortcutKey is null) return;

        var mode = _settings.ActivationMode;
        if (mode == SpeechRecognitionActivationMode.Toggle)
        {
            _heldShortcutKey = null;
            return;
        }

        var elapsedMs = Stopwatch.GetElapsedTime(_heldPressTimestamp).TotalMilliseconds;
        _heldShortcutKey = null;

        if (mode == SpeechRecognitionActivationMode.Hold || elapsedMs >= HoldActivationThresholdMs)
        {
            StopActiveAsync().Detach();
        }
    }

    private static bool MatchesShortcut(KeyEventArgs e, KeyboardShortcut shortcut) =>
        shortcut.IsValid &&
        e.Key == shortcut.Key &&
        (e.KeyModifiers & RelevantModifiers) == (shortcut.Modifiers & RelevantModifiers);

    private static bool IsModifierRelease(Key releasedKey, KeyModifiers modifiers) =>
        (modifiers.HasFlag(KeyModifiers.Control) && releasedKey is Key.LeftCtrl or Key.RightCtrl) ||
        (modifiers.HasFlag(KeyModifiers.Shift) && releasedKey is Key.LeftShift or Key.RightShift) ||
        (modifiers.HasFlag(KeyModifiers.Alt) && releasedKey is Key.LeftAlt or Key.RightAlt) ||
        (modifiers.HasFlag(KeyModifiers.Meta) && releasedKey is Key.LWin or Key.RWin);

    private void HandleServicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SpeechRecognitionService.Status)
            or nameof(SpeechRecognitionService.AudioLevel)
            or nameof(SpeechRecognitionService.IsAvailable)))
        {
            return;
        }

        RunOnUI(() =>
        {
            foreach (var attached in _chatInputs.Values)
            {
                attached.Button.Status = _service.Status;
                attached.Button.AudioLevel = _service.AudioLevel;
            }

            foreach (var dock in _toolbarDocks.Values)
            {
                dock.Button.IsVisible = _service.IsAvailable && dock.Toolbar.IsFreeformChatEnabled;
            }

            if (_service.Status == SpeechRecognitionStatus.Standby && _activeUiSession is { } active)
            {
                FinalizeUiSession(active);
            }
        });
    }

    private void HandleSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SpeechSettings.ChatShortcut) or nameof(SpeechSettings.ToolbarShortcut)))
        {
            return;
        }

        RunOnUI(() =>
        {
            foreach (var attached in _chatInputs.Values)
            {
                attached.Button.Shortcut = GetShortcut(attached.IsToolbar);
            }
        });
    }

    private static void RunOnUI(Action action)
    {
        if (Application.Current is null || Dispatcher.UIThread.CheckAccess())
        {
            action();
            return;
        }

        Dispatcher.UIThread.Post(action);
    }

    private static async Task RunOnUIAsync(Action action)
    {
        if (Application.Current is null || Dispatcher.UIThread.CheckAccess())
        {
            action();
            return;
        }

        try
        {
            await Dispatcher.UIThread.InvokeAsync(action).GetTask().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // UI dispatcher is shutting down during app exit.
        }
    }

    private void DetachChatInput(ChatInputArea area)
    {
        if (_chatInputs.Remove(area, out var attached))
        {
            attached.Dispose();
        }
    }

    private void DetachToolbar(TextSelectionToolbar toolbar)
    {
        if (_toolbars.Remove(toolbar, out var attached))
        {
            attached.Dispose();
        }
    }

    private void DetachToolbarDock(DockPanel dockPanel)
    {
        if (_toolbarDocks.Remove(dockPanel, out var attached))
        {
            attached.Dispose();
        }
    }

    private sealed class ActiveUiSession(ChatInputArea area, IChatTextCompositionSession composition)
    {
        public ChatInputArea Area { get; } = area;

        public IChatTextCompositionSession Composition { get; } = composition;

        public bool HasCommittedText { get; set; }
    }

    private sealed class AttachedChatInput : IDisposable
    {
        private readonly ChatInputSpeechConnector _owner;
        private readonly ChatInputArea _area;
        private readonly Action _undoVisual;
        private bool _isDisposed;

        public SpeechRecognitionButton Button { get; }

        public bool IsToolbar { get; }

        public AttachedChatInput(
            ChatInputSpeechConnector owner,
            ChatInputArea area,
            SpeechRecognitionButton button,
            bool isToolbar,
            Action undoVisual
        )
        {
            _owner = owner;
            _area = area;
            Button = button;
            IsToolbar = isToolbar;
            _undoVisual = undoVisual;

            _area.AddHandler(InputElement.KeyDownEvent, HandleKeyDown, RoutingStrategies.Tunnel);
            _area.AddHandler(InputElement.KeyUpEvent, HandleKeyUp, RoutingStrategies.Tunnel);
            _area.DetachedFromVisualTree += HandleDetached;
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            _area.RemoveHandler(InputElement.KeyDownEvent, HandleKeyDown);
            _area.RemoveHandler(InputElement.KeyUpEvent, HandleKeyUp);
            _area.DetachedFromVisualTree -= HandleDetached;

            Button.Command = null;
            Button.DataContext = null;
            _undoVisual();
        }

        private void HandleDetached(object? sender, VisualTreeAttachmentEventArgs e) => _owner.DetachChatInput(_area);

        private void HandleKeyDown(object? sender, KeyEventArgs e) =>
            _owner.HandleShortcutKeyDown(
                e,
                _owner.GetShortcut(IsToolbar),
                () => _owner.StartOnChatInputAsync(_area));

        private void HandleKeyUp(object? sender, KeyEventArgs e) =>
            _owner.HandleShortcutKeyUp(e, _owner.GetShortcut(IsToolbar));
    }

    private sealed class AttachedToolbar : IDisposable
    {
        private readonly ChatInputSpeechConnector _owner;
        private readonly TextSelectionToolbar _toolbar;
        private bool _isDisposed;

        public AttachedToolbar(ChatInputSpeechConnector owner, TextSelectionToolbar toolbar)
        {
            _owner = owner;
            _toolbar = toolbar;

            _toolbar.AddHandler(InputElement.KeyDownEvent, HandleKeyDown, RoutingStrategies.Tunnel);
            _toolbar.AddHandler(InputElement.KeyUpEvent, HandleKeyUp, RoutingStrategies.Tunnel);
            _toolbar.FreeformChatExiting += HandleFreeformChatExiting;
            _toolbar.DetachedFromVisualTree += HandleDetached;
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            _toolbar.RemoveHandler(InputElement.KeyDownEvent, HandleKeyDown);
            _toolbar.RemoveHandler(InputElement.KeyUpEvent, HandleKeyUp);
            _toolbar.FreeformChatExiting -= HandleFreeformChatExiting;
            _toolbar.DetachedFromVisualTree -= HandleDetached;
        }

        private void HandleDetached(object? sender, VisualTreeAttachmentEventArgs e) => _owner.DetachToolbar(_toolbar);

        private void HandleFreeformChatExiting()
        {
            if (_owner._activeUiSession is { Area: var activeArea } &&
                ReferenceEquals(activeArea.FindAncestorOfType<TextSelectionToolbar>(), _toolbar))
            {
                _owner._service.CancelSessionAsync().Detach();
                _owner.DisposeActiveUiSession();
            }
        }

        private void HandleKeyDown(object? sender, KeyEventArgs e)
        {
            if (_toolbar.IsFreeformChat || !_toolbar.IsFreeformChatEnabled) return;

            _owner.HandleShortcutKeyDown(
                e,
                _owner._settings.ToolbarShortcut,
                () => _owner.HandleToolbarMicClickedAsync(_toolbar));
        }

        private void HandleKeyUp(object? sender, KeyEventArgs e)
        {
            if (_toolbar.IsFreeformChat) return;
            _owner.HandleShortcutKeyUp(e, _owner._settings.ToolbarShortcut);
        }
    }

    private sealed class AttachedToolbarDock : IDisposable
    {
        private readonly ChatInputSpeechConnector _owner;
        private readonly DockPanel _dockPanel;
        private bool _isDisposed;

        public TextSelectionToolbar Toolbar { get; }

        public Button Button { get; }

        public AttachedToolbarDock(
            ChatInputSpeechConnector owner,
            TextSelectionToolbar toolbar,
            DockPanel dockPanel,
            Button button
        )
        {
            _owner = owner;
            Toolbar = toolbar;
            _dockPanel = dockPanel;
            Button = button;

            Button.Click += HandleClick;
            _dockPanel.DetachedFromVisualTree += HandleDetached;
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;

            Button.Click -= HandleClick;
            _dockPanel.DetachedFromVisualTree -= HandleDetached;
            Button.Content = null;
            _dockPanel.Children.Remove(Button);
        }

        private void HandleDetached(object? sender, VisualTreeAttachmentEventArgs e) =>
            _owner.DetachToolbarDock(_dockPanel);

        private void HandleClick(object? sender, RoutedEventArgs e) =>
            _owner.HandleToolbarMicClickedAsync(Toolbar).Detach();
    }
}
