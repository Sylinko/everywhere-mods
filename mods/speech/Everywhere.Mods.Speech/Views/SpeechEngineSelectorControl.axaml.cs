using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Everywhere.I18N;
using Everywhere.Mods.Speech.Abstractions;
using Everywhere.Mods.Speech.Configuration;
using Everywhere.Mods.Speech.I18N;

namespace Everywhere.Mods.Speech.Views;

/// <summary>
/// Settings control for selecting a registered <see cref="ISpeechRecognitionEngine"/>
/// and displaying its status and diagnostic notifications.
/// </summary>
public partial class SpeechEngineSelectorControl : UserControl
{
    private readonly SpeechSettings _settings;
    private bool _isAttached;
    private bool _isUpdatingSelection;
    private ISpeechRecognitionEngine? _displayedEngine;
    private IDisposable? _descriptionSubscription;

    public SpeechEngineSelectorControl() : this(new SpeechSettings())
    {
    }

    internal SpeechEngineSelectorControl(SpeechSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        RefreshEngines(null);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_isAttached)
        {
            _isAttached = true;
            SpeechRecognitionRegistry.EnginesChanged += HandleEnginesChanged;
            SpeechRecognitionRegistry.EngineRetiring += HandleEngineRetiringAsync;
        }

        RefreshEngines(null);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_isAttached)
        {
            _isAttached = false;
            SpeechRecognitionRegistry.EnginesChanged -= HandleEnginesChanged;
            SpeechRecognitionRegistry.EngineRetiring -= HandleEngineRetiringAsync;
        }

        DetachDisplayedEngine();
        EngineComboBox.ItemsSource = null;
        DataContext = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void HandleEnginesChanged(object? sender, EventArgs e)
    {
        if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => RefreshEngines(null));
            return;
        }

        RefreshEngines(null);
    }

    private ValueTask HandleEngineRetiringAsync(string retiringEngineId)
    {
        if (Application.Current is null || Dispatcher.UIThread.CheckAccess())
        {
            RetireEngineOnUi(retiringEngineId);
            return ValueTask.CompletedTask;
        }

        return new ValueTask(Dispatcher.UIThread.InvokeAsync(() => RetireEngineOnUi(retiringEngineId)).GetTask());
    }

    private void RetireEngineOnUi(string retiringEngineId)
    {
        if (_displayedEngine is not null &&
            string.Equals(_displayedEngine.Id, retiringEngineId, StringComparison.OrdinalIgnoreCase))
        {
            DetachDisplayedEngine();
        }

        RefreshEngines(retiringEngineId);
    }

    private void RefreshEngines(string? excludingEngineId)
    {
        _isUpdatingSelection = true;
        try
        {
            var engines = SpeechRecognitionRegistry.Engines;
            var options = new List<EngineOption>(engines.Count);
            foreach (var engine in engines)
            {
                if (!string.IsNullOrWhiteSpace(excludingEngineId) &&
                    string.Equals(engine.Id, excludingEngineId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                options.Add(new EngineOption(engine, engine.Descriptor.NameKey, BuildBadges(engine.Descriptor.Capabilities)));
            }

            EngineComboBox.ItemsSource = options;

            var hasAny = options.Count > 0;
            EngineComboBox.IsVisible = hasAny;
            EmptyStateTextBlock.IsVisible = !hasAny;

            if (!hasAny)
            {
                DetachDisplayedEngine();
                return;
            }

            var selectedOption = (!string.IsNullOrWhiteSpace(_settings.SelectedEngineId)
                    ? options.FirstOrDefault(o => string.Equals(o.Engine.Id, _settings.SelectedEngineId, StringComparison.OrdinalIgnoreCase))
                    : null)
                ?? options.FirstOrDefault(o => o.Engine.IsSupported)
                ?? options[0];

            EngineComboBox.SelectedItem = selectedOption;
            ApplyDisplayedEngine(selectedOption.Engine);
        }
        finally
        {
            _isUpdatingSelection = false;
        }
    }

    private void HandleSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingSelection || EngineComboBox.SelectedItem is not EngineOption option) return;

        _settings.SelectedEngineId = option.Engine.Id;
        ApplyDisplayedEngine(option.Engine);
    }

    private void ApplyDisplayedEngine(ISpeechRecognitionEngine engine)
    {
        if (!ReferenceEquals(_displayedEngine, engine))
        {
            DetachDisplayedEngine();
            _displayedEngine = engine;
        }

        _descriptionSubscription?.Dispose();
        _descriptionSubscription = null;

        EngineDescriptionTextBlock.IsVisible = engine.Descriptor.DescriptionKey is not null;
        if (engine.Descriptor.DescriptionKey is { } descKey)
        {
            _descriptionSubscription = EngineDescriptionTextBlock.Bind(TextBlock.TextProperty, descKey);
        }
        else
        {
            EngineDescriptionTextBlock.Text = null;
        }

        UnsupportedToast.IsVisible = !engine.IsSupported;

        NotificationsItemsControl.ItemsSource = engine.Notifications;
        NotificationsItemsControl.IsVisible = true;
    }

    private void DetachDisplayedEngine()
    {
        _displayedEngine = null;
        _descriptionSubscription?.Dispose();
        _descriptionSubscription = null;
        EngineDescriptionTextBlock.Text = null;
        EngineDescriptionTextBlock.IsVisible = false;

        UnsupportedToast.IsVisible = false;

        NotificationsItemsControl.ItemsSource = null;
        NotificationsItemsControl.IsVisible = false;
    }

    private static IReadOnlyList<CapabilityBadge> BuildBadges(SpeechRecognitionCapabilities capabilities)
    {
        var list = new List<CapabilityBadge>(4);
        if (capabilities.HasFlag(SpeechRecognitionCapabilities.SystemNative))
        {
            list.Add(new CapabilityBadge(new DynamicLocaleKey(LocaleKey.SpeechEngineSelector_Capability_SystemNative)));
        }

        if (capabilities.HasFlag(SpeechRecognitionCapabilities.Offline))
        {
            list.Add(new CapabilityBadge(new DynamicLocaleKey(LocaleKey.SpeechEngineSelector_Capability_Offline)));
        }

        if (capabilities.HasFlag(SpeechRecognitionCapabilities.Streaming))
        {
            list.Add(new CapabilityBadge(new DynamicLocaleKey(LocaleKey.SpeechEngineSelector_Capability_Streaming)));
        }

        if (capabilities.HasFlag(SpeechRecognitionCapabilities.Batch))
        {
            list.Add(new CapabilityBadge(new DynamicLocaleKey(LocaleKey.SpeechEngineSelector_Capability_Batch)));
        }

        return list;
    }
}

internal sealed record EngineOption(
    ISpeechRecognitionEngine Engine,
    IDynamicLocaleKey NameKey,
    IReadOnlyList<CapabilityBadge> Badges
);

internal sealed record CapabilityBadge(IDynamicLocaleKey BadgeKey);
