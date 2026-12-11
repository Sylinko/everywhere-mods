using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Everywhere.Extensions;
using Everywhere.I18N;
using Everywhere.Mods.Speech.SherpaOnnx.Configuration;
using Everywhere.Mods.Speech.SherpaOnnx.I18N;
using Everywhere.Mods.Speech.SherpaOnnx.Models;
using ShadUI;

namespace Everywhere.Mods.Speech.SherpaOnnx.Views;

/// <summary>
/// Splits Zipformer models into a selectable installed list and a non-selectable uninstalled list,
/// keeping background downloads and progress tracking alive across navigation.
/// </summary>
public partial class SherpaOnnxModelSelector : UserControl
{
    public static readonly DirectProperty<SherpaOnnxModelSelector, IDynamicLocaleKey?> StorageSummaryKeyProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxModelSelector, IDynamicLocaleKey?>(
            nameof(StorageSummaryKey),
            o => o.StorageSummaryKey);

    public static readonly DirectProperty<SherpaOnnxModelSelector, bool> HasInstalledModelsProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxModelSelector, bool>(
            nameof(HasInstalledModels),
            o => o.HasInstalledModels);

    public static readonly DirectProperty<SherpaOnnxModelSelector, bool> HasAvailableModelsProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxModelSelector, bool>(
            nameof(HasAvailableModels),
            o => o.HasAvailableModels);

    private readonly SherpaOnnxSettings _settings;
    private readonly SherpaOnnxModelRegistry? _registry;
    private readonly SherpaOnnxModelInstaller? _installer;
    private readonly ILauncher? _launcher;
    private readonly List<SherpaOnnxModelRowViewModel> _rows = [];
    private readonly Dictionary<string, SherpaOnnxModelRowViewModel> _rowsById = new(StringComparer.OrdinalIgnoreCase);
    private readonly ObservableCollection<SherpaOnnxModelRowViewModel> _installedRows = [];
    private readonly ObservableCollection<SherpaOnnxModelRowViewModel> _availableRows = [];

    private IDynamicLocaleKey? _storageSummaryKey;
    private bool _hasInstalledModels;
    private bool _hasAvailableModels;
    private bool _isAttached;
    private bool _isSyncingSelection;

    public SherpaOnnxModelSelector() : this(new SherpaOnnxSettings(), null, null, null)
    {
    }

    internal SherpaOnnxModelSelector(
        SherpaOnnxSettings settings,
        SherpaOnnxModelRegistry? registry,
        SherpaOnnxModelInstaller? installer,
        ILauncher? launcher
    )
    {
        _settings = settings;
        _registry = registry;
        _installer = installer;
        _launcher = launcher;
        InitializeComponent();
        BuildRows();
        SyncAllRowsFromInstaller();
        UpdateStorageSummary();
    }

    public IDynamicLocaleKey? StorageSummaryKey
    {
        get => _storageSummaryKey;
        private set => SetAndRaise(StorageSummaryKeyProperty, ref _storageSummaryKey, value);
    }

    public bool HasInstalledModels
    {
        get => _hasInstalledModels;
        private set => SetAndRaise(HasInstalledModelsProperty, ref _hasInstalledModels, value);
    }

    public bool HasAvailableModels
    {
        get => _hasAvailableModels;
        private set => SetAndRaise(HasAvailableModelsProperty, ref _hasAvailableModels, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_isAttached)
        {
            _isAttached = true;
            _settings.PropertyChanged += HandleSettingsPropertyChanged;
            if (_installer is not null)
            {
                _installer.ModelStateChanged += HandleInstallerModelStateChanged;
            }
        }

        if (InstalledModelsListBox.ItemsSource is null)
        {
            InstalledModelsListBox.ItemsSource = _installedRows;
        }

        if (AvailableModelsItemsControl.ItemsSource is null)
        {
            AvailableModelsItemsControl.ItemsSource = _availableRows;
        }

        OpenFolderButton.IsVisible = _installer is not null && _launcher is not null;

        // Immediately sync any in-flight background downloads before probing disk states.
        SyncAllRowsFromInstaller();
        UpdateStorageSummary();
        RefreshIdleStatesAsync().Detach();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_isAttached)
        {
            _isAttached = false;
            _settings.PropertyChanged -= HandleSettingsPropertyChanged;
            if (_installer is not null)
            {
                _installer.ModelStateChanged -= HandleInstallerModelStateChanged;
            }
        }

        _isSyncingSelection = true;
        try
        {
            InstalledModelsListBox.SelectedItem = null;
            InstalledModelsListBox.ItemsSource = null;
            AvailableModelsItemsControl.ItemsSource = null;
        }
        finally
        {
            _isSyncingSelection = false;
        }

        DataContext = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void BuildRows()
    {
        _rows.Clear();
        _rowsById.Clear();
        _installedRows.Clear();
        _availableRows.Clear();

        if (_registry is null) return;

        foreach (var model in _registry.Models)
        {
            var row = new SherpaOnnxModelRowViewModel(model);
            _rows.Add(row);
            _rowsById[model.Id] = row;
        }

        InstalledModelsListBox.ItemsSource = _installedRows;
        AvailableModelsItemsControl.ItemsSource = _availableRows;
    }

    private async Task RefreshIdleStatesAsync()
    {
        if (_installer is null) return;

        await _installer.RefreshAllStatesAsync().ConfigureAwait(true);
        SyncAllRowsFromInstaller();
        UpdateStorageSummary();
    }

    private void HandleSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SherpaOnnxSettings.ModelId)) return;

        Dispatcher.UIThread.Post(SyncSelection);
    }

    private void HandleInstallerModelStateChanged(object? sender, string modelId)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_installer is null) return;

            if (!_rowsById.TryGetValue(modelId, out var row))
            {
                var packageStatus = _installer.GetModelStatus(modelId);
                if (!packageStatus.IsBusy)
                {
                    UpdateStorageSummary();
                }

                return;
            }

            var previousState = row.State;
            var status = _installer.GetModelStatus(modelId);
            row.ApplyStatus(status);

            if (status.State != previousState)
            {
                ReconcileBuckets();
                UpdateStorageSummary();
                SyncSelection();

                if (status.State == SherpaOnnxModelInstallState.DownloadFailed &&
                    !string.IsNullOrWhiteSpace(status.ErrorMessage))
                {
                    ToastManager.Error(
                        LocaleKey.SherpaOnnxModelSelector_ErrorTitle.I18N(),
                        status.ErrorMessage);
                }
            }
        });
    }

    private void HandleInstalledSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingSelection) return;

        if (InstalledModelsListBox.SelectedItem is SherpaOnnxModelRowViewModel selected &&
            selected.State == SherpaOnnxModelInstallState.Installed)
        {
            _settings.ModelId = selected.Model.Id;
            return;
        }

        SyncSelection();
    }

    private void HandleDownloadRowClick(object? sender, RoutedEventArgs e)
    {
        if (_installer is null || sender is not Control { Tag: SherpaOnnxModelRowViewModel row }) return;

        _installer.StartDownload(row.Model.Id);
    }

    private void HandleCancelRowClick(object? sender, RoutedEventArgs e)
    {
        if (_installer is null || sender is not Control { Tag: SherpaOnnxModelRowViewModel row }) return;

        _installer.CancelDownload(row.Model.Id);
    }

    private void HandleDeleteRowClick(object? sender, RoutedEventArgs e)
    {
        if (_installer is null || sender is not Control { Tag: SherpaOnnxModelRowViewModel row }) return;

        DeleteRowAsync(row).Detach();
    }

    private async Task DeleteRowAsync(SherpaOnnxModelRowViewModel row)
    {
        if (_installer is null) return;

        await _installer.DeleteModelAsync(row.Model.Id).ConfigureAwait(true);
        row.ApplyStatus(_installer.GetModelStatus(row.Model.Id));

        ReconcileBuckets();

        if (string.Equals(_settings.ModelId, row.Model.Id, StringComparison.OrdinalIgnoreCase) &&
            _installedRows.Count > 0)
        {
            _settings.ModelId = _installedRows[0].Model.Id;
        }

        SyncSelection();
        UpdateStorageSummary();
    }

    private void HandleOpenFolderClick(object? sender, RoutedEventArgs e)
    {
        if (_installer is null || _launcher is null) return;

        var dir = new DirectoryInfo(_installer.GetModelsDirectory());
        _launcher.LaunchDirectoryInfoAsync(dir).Detach();
    }

    private void SyncAllRowsFromInstaller()
    {
        if (_installer is not null)
        {
            foreach (var row in _rows)
            {
                row.ApplyStatus(_installer.GetModelStatus(row.Model.Id));
            }
        }

        ReconcileBuckets();
        SyncSelection();
    }

    private void ReconcileBuckets()
    {
        _isSyncingSelection = true;
        try
        {
            ReconcileBucket(_installedRows, static row => row.State == SherpaOnnxModelInstallState.Installed);
            ReconcileBucket(_availableRows, static row => row.State != SherpaOnnxModelInstallState.Installed);
        }
        finally
        {
            _isSyncingSelection = false;
        }

        HasInstalledModels = _installedRows.Count > 0;
        HasAvailableModels = _availableRows.Count > 0;
    }

    private void ReconcileBucket(
        ObservableCollection<SherpaOnnxModelRowViewModel> target,
        Func<SherpaOnnxModelRowViewModel, bool> predicate
    )
    {
        var desired = _rows.Where(predicate).ToList();

        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!desired.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var item = desired[i];
            if (i < target.Count && ReferenceEquals(target[i], item)) continue;

            var existingIndex = target.IndexOf(item);
            if (existingIndex >= 0)
            {
                target.Move(existingIndex, i);
            }
            else
            {
                target.Insert(i, item);
            }
        }
    }

    private void SyncSelection()
    {
        var activeModelId = _registry?.GetModel(_settings.ModelId).Id ?? _settings.ModelId;
        var selectedRow = _installedRows.FirstOrDefault(
            row => string.Equals(row.Model.Id, activeModelId, StringComparison.OrdinalIgnoreCase))
            ?? _installedRows.FirstOrDefault();

        _isSyncingSelection = true;
        try
        {
            InstalledModelsListBox.SelectedItem = selectedRow;
        }
        finally
        {
            _isSyncingSelection = false;
        }
    }

    private void UpdateStorageSummary()
    {
        var usedBytes = _installer?.CalculateInstalledStorageBytes() ?? 0L;
        StorageSummaryKey = new FormattedDynamicLocaleKey(
            LocaleKey.SherpaOnnxModelSelector_StorageUsed,
            new DirectLocaleKey(FormatSize(usedBytes)));
    }

    internal static string FormatSize(long bytes)
    {
        if (bytes >= 1024L * 1024L * 1024L)
        {
            return $"{bytes / (1024d * 1024d * 1024d):0.##} GB";
        }

        if (bytes >= 1024L * 1024L)
        {
            return $"{bytes / (1024d * 1024d):0.#} MB";
        }

        return bytes > 0 ? $"{bytes / 1024d:0.#} KB" : "0 MB";
    }

    internal static IDynamicLocaleKey? FormatDownloadSubtitleKey(SherpaOnnxModelStatus status)
    {
        return status.State switch
        {
            SherpaOnnxModelInstallState.Downloading when status.BytesPerSecond > 1d => BuildDownloadingStatsKey(status),
            SherpaOnnxModelInstallState.Downloading => new DynamicLocaleKey(LocaleKey.SherpaOnnxModelSelector_Connecting),
            SherpaOnnxModelInstallState.Verifying => new DynamicLocaleKey(LocaleKey.SherpaOnnxModelSelector_Verifying),
            SherpaOnnxModelInstallState.Installing => new DynamicLocaleKey(LocaleKey.SherpaOnnxModelSelector_Installing),
            _ => null
        };
    }

    private static IDynamicLocaleKey BuildDownloadingStatsKey(SherpaOnnxModelStatus status)
    {
        var speedKey = new DirectLocaleKey(FormatSize((long)Math.Round(status.BytesPerSecond)));
        var downloadedKey = new DirectLocaleKey(FormatSize(status.DownloadedBytes));
        var totalKey = new DirectLocaleKey(FormatSize(status.TotalBytes));

        if (status.EstimatedRemaining is { } eta && eta > TimeSpan.Zero)
        {
            return new FormattedDynamicLocaleKey(
                LocaleKey.SherpaOnnxModelSelector_DownloadStatsWithEta,
                speedKey,
                downloadedKey,
                totalKey,
                FormatEtaKey(eta));
        }

        return new FormattedDynamicLocaleKey(
            LocaleKey.SherpaOnnxModelSelector_DownloadStats,
            speedKey,
            downloadedKey,
            totalKey);
    }

    private static IDynamicLocaleKey FormatEtaKey(TimeSpan eta)
    {
        var totalSeconds = Math.Max(1, (int)Math.Ceiling(eta.TotalSeconds));
        if (totalSeconds < 60)
        {
            return new FormattedDynamicLocaleKey(
                LocaleKey.SherpaOnnxModelSelector_EtaSeconds,
                new DirectLocaleKey($"{totalSeconds}"));
        }

        if (totalSeconds < 3600)
        {
            var minutes = totalSeconds / 60;
            var seconds = totalSeconds % 60;
            return new FormattedDynamicLocaleKey(
                LocaleKey.SherpaOnnxModelSelector_EtaMinutesSeconds,
                new DirectLocaleKey($"{minutes}"),
                new DirectLocaleKey($"{seconds}"));
        }

        var hours = totalSeconds / 3600;
        var remainingMinutes = (totalSeconds % 3600) / 60;
        return new FormattedDynamicLocaleKey(
            LocaleKey.SherpaOnnxModelSelector_EtaHoursMinutes,
            new DirectLocaleKey($"{hours}"),
            new DirectLocaleKey($"{remainingMinutes}"));
    }
}

internal sealed partial class SherpaOnnxModelRowViewModel : ObservableObject
{
    public SherpaOnnxModelMetadata Model { get; }

    public IDynamicLocaleKey NameKey { get; }

    public IDynamicLocaleKey LanguageSummaryKey { get; }

    public string SizeText { get; }

    public bool IsRecommended => Model.IsRecommended;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(IsDownloading))]
    [NotifyPropertyChangedFor(nameof(IsIndeterminate))]
    [NotifyPropertyChangedFor(nameof(CanDownload))]
    [NotifyPropertyChangedFor(nameof(CanRetry))]
    [NotifyPropertyChangedFor(nameof(CanDelete))]
    [NotifyPropertyChangedFor(nameof(HasErrorBanner))]
    [NotifyPropertyChangedFor(nameof(RetryLabelKey))]
    public partial SherpaOnnxModelInstallState State { get; private set; } = SherpaOnnxModelInstallState.NotInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercentText))]
    public partial double ProgressPercent { get; private set; }

    [ObservableProperty]
    public partial IDynamicLocaleKey? DownloadSubtitleKey { get; private set; }

    [ObservableProperty]
    public partial IDynamicLocaleKey? ErrorTextKey { get; private set; }

    public bool IsBusy => State is
        SherpaOnnxModelInstallState.Downloading or
        SherpaOnnxModelInstallState.Verifying or
        SherpaOnnxModelInstallState.Installing;

    public bool IsDownloading => State == SherpaOnnxModelInstallState.Downloading;

    public bool IsIndeterminate => State is
        SherpaOnnxModelInstallState.Verifying or
        SherpaOnnxModelInstallState.Installing;

    public bool CanDownload => State == SherpaOnnxModelInstallState.NotInstalled;

    public bool CanRetry => State is SherpaOnnxModelInstallState.Corrupted or SherpaOnnxModelInstallState.DownloadFailed;

    public bool CanDelete => !IsBusy && State is SherpaOnnxModelInstallState.Installed or SherpaOnnxModelInstallState.Corrupted;

    public bool HasErrorBanner => State is SherpaOnnxModelInstallState.Corrupted or SherpaOnnxModelInstallState.DownloadFailed;

    public string ProgressPercentText => $"{Math.Round(ProgressPercent):0}%";

    public IDynamicLocaleKey RetryLabelKey => State == SherpaOnnxModelInstallState.Corrupted
        ? new DynamicLocaleKey(LocaleKey.SherpaOnnxModelSelector_Repair)
        : new DynamicLocaleKey(LocaleKey.SherpaOnnxModelSelector_Retry);

    public SherpaOnnxModelRowViewModel(SherpaOnnxModelMetadata model)
    {
        Model = model;
        NameKey = new DynamicLocaleKey(model.DisplayNameKey);
        LanguageSummaryKey = new DynamicLocaleKey(model.LanguageSummaryKey);
        SizeText = SherpaOnnxModelSelector.FormatSize(model.ArchiveSize);
    }

    public void ApplyStatus(SherpaOnnxModelStatus status)
    {
        State = status.State;
        ProgressPercent = Math.Clamp(status.Progress * 100.0, 0.0, 100.0);
        DownloadSubtitleKey = SherpaOnnxModelSelector.FormatDownloadSubtitleKey(status);

        ErrorTextKey = status.State switch
        {
            SherpaOnnxModelInstallState.Corrupted => new DynamicLocaleKey(LocaleKey.SherpaOnnxModelSelector_Corrupted),
            SherpaOnnxModelInstallState.DownloadFailed => !string.IsNullOrWhiteSpace(status.ErrorMessage)
                ? new DirectLocaleKey(status.ErrorMessage)
                : new DynamicLocaleKey(LocaleKey.SherpaOnnxModelSelector_ErrorTitle),
            _ => null
        };
    }
}
