using System.ComponentModel;
using Avalonia;
using Avalonia.Threading;
using Everywhere.Configuration;
using Everywhere.I18N;
using Everywhere.Mods.Speech.Abstractions;
using Tabler.Avalonia;
using ZLinq;

namespace Everywhere.Mods.Speech.Configuration;

/// <summary>
/// Registers the Speech Recognition category inside the Host settings sidebar
/// and dynamically promotes the active engine's settings groups to top-level cards.
/// </summary>
internal sealed class SpeechSettingsCategory : ISettingsCategory, IDisposable
{
    public const string CategoryRouteKey = "SpeechRecognition";

    private readonly SpeechSettings _settings;
    private readonly List<SettingsItem> _dynamicEngineItems = [];
    private bool _isDisposed;

    public int Index => 55;

    public string RouteKey => CategoryRouteKey;

    public TablerIconKind Icon => TablerIconKind.Microphone;

    public IDynamicLocaleKey TitleKey { get; } = new DynamicLocaleKey(LocaleKey.SpeechSettingsCategory_Title);

    public IDynamicLocaleKey? DescriptionKey { get; } = new DynamicLocaleKey(LocaleKey.SpeechSettingsCategory_Description);

    public SettingsItems SettingsItems { get; } = [];

    public SpeechSettingsCategory(SpeechSettings settings)
    {
        _settings = settings;
        foreach (var item in settings.SettingsItems)
        {
            SettingsItems.Add(item);
        }

        _settings.PropertyChanged += HandleSettingsPropertyChanged;
        SpeechRecognitionRegistry.EnginesChanged += HandleEnginesChanged;
        SpeechRecognitionRegistry.EngineRetiring += HandleEngineRetiringAsync;

        RefreshEngineSettings(excludingEngineId: null);
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _settings.PropertyChanged -= HandleSettingsPropertyChanged;
        SpeechRecognitionRegistry.EnginesChanged -= HandleEnginesChanged;
        SpeechRecognitionRegistry.EngineRetiring -= HandleEngineRetiringAsync;

        if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            try
            {
                Dispatcher.UIThread.Invoke(ClearOnUIThread);
            }
            catch (OperationCanceledException)
            {
                // UI dispatcher is shutting down during app exit.
            }
        }
        else
        {
            ClearOnUIThread();
        }
    }

    private void ClearOnUIThread()
    {
        RemoveDynamicEngineItems();
        SettingsItems.Clear();
    }

    private void HandleSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SpeechSettings.SelectedEngineId)) return;
        ScheduleRefreshEngineSettings(excludingEngineId: null);
    }

    private void HandleEnginesChanged(object? sender, EventArgs e) =>
        ScheduleRefreshEngineSettings(excludingEngineId: null);

    private ValueTask HandleEngineRetiringAsync(string retiringEngineId)
    {
        if (_isDisposed) return ValueTask.CompletedTask;

        if (Application.Current is null || Dispatcher.UIThread.CheckAccess())
        {
            RefreshEngineSettings(retiringEngineId);
            return ValueTask.CompletedTask;
        }

        return new ValueTask(Dispatcher.UIThread.InvokeAsync(() => RefreshEngineSettings(retiringEngineId)).GetTask());
    }

    private void ScheduleRefreshEngineSettings(string? excludingEngineId)
    {
        if (_isDisposed) return;

        if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => RefreshEngineSettings(excludingEngineId));
            return;
        }

        RefreshEngineSettings(excludingEngineId);
    }

    private void RefreshEngineSettings(string? excludingEngineId)
    {
        if (_isDisposed) return;

        RemoveDynamicEngineItems();

        var activeEngine = ResolveActiveEngine(excludingEngineId);
        var engineItems = activeEngine?.CreateSettingsItems();
        if (engineItems is not { Count: > 0 }) return;

        var insertIndex = SettingsItems.Count > 0 ? 1 : 0;
        var hasOnlyGroups = engineItems.All(static item => item is SettingsGroupItem);
        if (hasOnlyGroups)
        {
            foreach (var item in engineItems)
            {
                SettingsItems.Insert(insertIndex++, item);
                _dynamicEngineItems.Add(item);
            }

            return;
        }

        var wrappedGroup = new SettingsGroupItem
        {
            GroupName = LocaleKey.SpeechSettings_Group_EngineOptions,
            Children = engineItems
        };
        SettingsItems.Insert(insertIndex, wrappedGroup);
        _dynamicEngineItems.Add(wrappedGroup);
    }

    private void RemoveDynamicEngineItems()
    {
        if (_dynamicEngineItems.Count == 0) return;

        foreach (var item in _dynamicEngineItems)
        {
            SettingsItems.Remove(item);
        }

        _dynamicEngineItems.Clear();
    }

    private ISpeechRecognitionEngine? ResolveActiveEngine(string? excludingEngineId)
    {
        var engines = SpeechRecognitionRegistry.Engines
            .AsValueEnumerable()
            .Where(engine =>
                string.IsNullOrWhiteSpace(excludingEngineId) ||
                !string.Equals(engine.Id, excludingEngineId, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (engines.Length == 0) return null;

        if (!string.IsNullOrWhiteSpace(_settings.SelectedEngineId) &&
            engines.AsValueEnumerable()
                .FirstOrDefault(e => string.Equals(e.Id, _settings.SelectedEngineId, StringComparison.OrdinalIgnoreCase)) is { } selected)
        {
            return selected;
        }

        return engines.AsValueEnumerable().FirstOrDefault(static e => e.IsSupported) ?? engines[0];
    }
}
