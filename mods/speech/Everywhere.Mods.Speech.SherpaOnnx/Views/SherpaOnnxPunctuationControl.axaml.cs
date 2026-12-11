using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Everywhere.Extensions;
using Everywhere.I18N;
using Everywhere.Mods.Speech.SherpaOnnx.Configuration;
using Everywhere.Mods.Speech.SherpaOnnx.I18N;
using Everywhere.Mods.Speech.SherpaOnnx.Models;
using ShadUI;

namespace Everywhere.Mods.Speech.SherpaOnnx.Views;

/// <summary>
/// Interactive control for managing the optional CT-Transformer punctuation model and toggling
/// automatic punctuation once installed. Download actions and the enable switch remain mutually exclusive.
/// </summary>
public partial class SherpaOnnxPunctuationControl : UserControl
{
    public static readonly DirectProperty<SherpaOnnxPunctuationControl, bool> IsPunctuationEnabledProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, bool>(
            nameof(IsPunctuationEnabled),
            o => o.IsPunctuationEnabled,
            (o, v) => o.IsPunctuationEnabled = v);

    public static readonly DirectProperty<SherpaOnnxPunctuationControl, SherpaOnnxModelInstallState> StateProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, SherpaOnnxModelInstallState>(
            nameof(State),
            o => o.State);

    public static readonly DirectProperty<SherpaOnnxPunctuationControl, double> ProgressPercentProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, double>(
            nameof(ProgressPercent),
            o => o.ProgressPercent);

    public static readonly DirectProperty<SherpaOnnxPunctuationControl, string> ProgressPercentTextProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, string>(
            nameof(ProgressPercentText),
            o => o.ProgressPercentText);

    public static readonly DirectProperty<SherpaOnnxPunctuationControl, IDynamicLocaleKey?> DownloadSubtitleKeyProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, IDynamicLocaleKey?>(
            nameof(DownloadSubtitleKey),
            o => o.DownloadSubtitleKey);

    public static readonly DirectProperty<SherpaOnnxPunctuationControl, IDynamicLocaleKey?> ErrorTextKeyProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, IDynamicLocaleKey?>(
            nameof(ErrorTextKey),
            o => o.ErrorTextKey);

    public static readonly DirectProperty<SherpaOnnxPunctuationControl, bool> IsBusyProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, bool>(
            nameof(IsBusy),
            o => o.IsBusy);

    public static readonly DirectProperty<SherpaOnnxPunctuationControl, bool> IsDownloadingProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, bool>(
            nameof(IsDownloading),
            o => o.IsDownloading);

    public static readonly DirectProperty<SherpaOnnxPunctuationControl, bool> IsIndeterminateProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, bool>(
            nameof(IsIndeterminate),
            o => o.IsIndeterminate);

    public static readonly DirectProperty<SherpaOnnxPunctuationControl, bool> CanDownloadProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, bool>(
            nameof(CanDownload),
            o => o.CanDownload);

    public static readonly DirectProperty<SherpaOnnxPunctuationControl, bool> CanRetryProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, bool>(
            nameof(CanRetry),
            o => o.CanRetry);

    public static readonly DirectProperty<SherpaOnnxPunctuationControl, bool> CanDeleteProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, bool>(
            nameof(CanDelete),
            o => o.CanDelete);

    public static readonly DirectProperty<SherpaOnnxPunctuationControl, bool> IsInstalledProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, bool>(
            nameof(IsInstalled),
            o => o.IsInstalled);

    public static readonly DirectProperty<SherpaOnnxPunctuationControl, bool> HasErrorBannerProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, bool>(
            nameof(HasErrorBanner),
            o => o.HasErrorBanner);

    public static readonly DirectProperty<SherpaOnnxPunctuationControl, IDynamicLocaleKey?> RetryLabelKeyProperty =
        AvaloniaProperty.RegisterDirect<SherpaOnnxPunctuationControl, IDynamicLocaleKey?>(
            nameof(RetryLabelKey),
            o => o.RetryLabelKey);

    private readonly SherpaOnnxSettings _settings;
    private readonly SherpaOnnxPunctuationModelMetadata? _model;
    private readonly SherpaOnnxModelInstaller? _installer;

    private bool _isAttached;
    private bool _isPunctuationEnabled;
    private SherpaOnnxModelInstallState _state = SherpaOnnxModelInstallState.NotInstalled;
    private double _progressPercent;
    private string _progressPercentText = "0%";
    private IDynamicLocaleKey? _downloadSubtitleKey;
    private IDynamicLocaleKey? _errorTextKey;
    private bool _isBusy;
    private bool _isDownloading;
    private bool _isIndeterminate;
    private bool _canDownload = true;
    private bool _canRetry;
    private bool _canDelete;
    private bool _isInstalled;
    private bool _hasErrorBanner;
    private IDynamicLocaleKey? _retryLabelKey;

    public SherpaOnnxPunctuationControl() : this(new SherpaOnnxSettings(), null, null)
    {
    }

    internal SherpaOnnxPunctuationControl(
        SherpaOnnxSettings settings,
        SherpaOnnxModelRegistry? registry,
        SherpaOnnxModelInstaller? installer
    )
    {
        _settings = settings;
        _model = registry?.PunctuationModel;
        _installer = installer;
        SizeText = SherpaOnnxModelSelector.FormatSize(_model?.ArchiveSize ?? 0L);

        InitializeComponent();

        if (_model is not null && _installer is not null)
        {
            ApplyStatus(_installer.GetModelStatus(_model.Id));
        }
        else
        {
            UpdateDerivedFlags();
        }

        _isPunctuationEnabled = IsInstalled && _settings.IsPunctuationEnabled;
    }

    public string SizeText { get; }

    public bool IsPunctuationEnabled
    {
        get => _isPunctuationEnabled;
        set
        {
            var effective = IsInstalled && value;
            if (SetAndRaise(IsPunctuationEnabledProperty, ref _isPunctuationEnabled, effective))
            {
                _settings.IsPunctuationEnabled = effective;
            }
        }
    }

    public SherpaOnnxModelInstallState State
    {
        get => _state;
        private set => SetAndRaise(StateProperty, ref _state, value);
    }

    public double ProgressPercent
    {
        get => _progressPercent;
        private set => SetAndRaise(ProgressPercentProperty, ref _progressPercent, value);
    }

    public string ProgressPercentText
    {
        get => _progressPercentText;
        private set => SetAndRaise(ProgressPercentTextProperty, ref _progressPercentText, value);
    }

    public IDynamicLocaleKey? DownloadSubtitleKey
    {
        get => _downloadSubtitleKey;
        private set => SetAndRaise(DownloadSubtitleKeyProperty, ref _downloadSubtitleKey, value);
    }

    public IDynamicLocaleKey? ErrorTextKey
    {
        get => _errorTextKey;
        private set => SetAndRaise(ErrorTextKeyProperty, ref _errorTextKey, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetAndRaise(IsBusyProperty, ref _isBusy, value);
    }

    public bool IsDownloading
    {
        get => _isDownloading;
        private set => SetAndRaise(IsDownloadingProperty, ref _isDownloading, value);
    }

    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        private set => SetAndRaise(IsIndeterminateProperty, ref _isIndeterminate, value);
    }

    public bool CanDownload
    {
        get => _canDownload;
        private set => SetAndRaise(CanDownloadProperty, ref _canDownload, value);
    }

    public bool CanRetry
    {
        get => _canRetry;
        private set => SetAndRaise(CanRetryProperty, ref _canRetry, value);
    }

    public bool CanDelete
    {
        get => _canDelete;
        private set => SetAndRaise(CanDeleteProperty, ref _canDelete, value);
    }

    public bool IsInstalled
    {
        get => _isInstalled;
        private set => SetAndRaise(IsInstalledProperty, ref _isInstalled, value);
    }

    public bool HasErrorBanner
    {
        get => _hasErrorBanner;
        private set => SetAndRaise(HasErrorBannerProperty, ref _hasErrorBanner, value);
    }

    public IDynamicLocaleKey? RetryLabelKey
    {
        get => _retryLabelKey;
        private set => SetAndRaise(RetryLabelKeyProperty, ref _retryLabelKey, value);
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

        if (_model is not null && _installer is not null)
        {
            ApplyStatus(_installer.GetModelStatus(_model.Id));
            RefreshIdleStateAsync().Detach();
        }
        else
        {
            UpdateDerivedFlags();
        }

        SyncEffectiveToggle();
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

        DataContext = null;
        base.OnDetachedFromVisualTree(e);
    }

    private async Task RefreshIdleStateAsync()
    {
        if (_model is null || _installer is null) return;

        await _installer.RefreshStateAsync(_model.Id).ConfigureAwait(true);
        ApplyStatus(_installer.GetModelStatus(_model.Id));
        SyncEffectiveToggle();
    }

    private void HandleSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SherpaOnnxSettings.IsPunctuationEnabled)) return;

        Dispatcher.UIThread.Post(SyncEffectiveToggle);
    }

    private void HandleInstallerModelStateChanged(object? sender, string modelId)
    {
        if (_model is null || !string.Equals(_model.Id, modelId, StringComparison.OrdinalIgnoreCase)) return;

        Dispatcher.UIThread.Post(() =>
        {
            if (_installer is null) return;

            var previousState = State;
            var status = _installer.GetModelStatus(_model.Id);
            ApplyStatus(status);
            SyncEffectiveToggle();

            if (status.State != previousState &&
                status.State == SherpaOnnxModelInstallState.DownloadFailed &&
                !string.IsNullOrWhiteSpace(status.ErrorMessage))
            {
                ToastManager.Error(
                    LocaleKey.SherpaOnnxModelSelector_ErrorTitle.I18N(),
                    status.ErrorMessage);
            }
        });
    }

    private void HandleDownloadClick(object? sender, RoutedEventArgs e)
    {
        if (_model is null || _installer is null) return;

        _installer.StartDownload(_model.Id);
    }

    private void HandleCancelClick(object? sender, RoutedEventArgs e)
    {
        if (_model is null || _installer is null) return;

        _installer.CancelDownload(_model.Id);
    }

    private void HandleDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (_model is null || _installer is null) return;

        DeleteModelAsync().Detach();
    }

    private async Task DeleteModelAsync()
    {
        if (_model is null || _installer is null) return;

        await _installer.DeleteModelAsync(_model.Id).ConfigureAwait(true);
        _settings.IsPunctuationEnabled = false;
        ApplyStatus(_installer.GetModelStatus(_model.Id));
        SyncEffectiveToggle();
    }

    private void SyncEffectiveToggle()
    {
        var effective = IsInstalled && _settings.IsPunctuationEnabled;
        SetAndRaise(IsPunctuationEnabledProperty, ref _isPunctuationEnabled, effective);
    }

    private void ApplyStatus(SherpaOnnxModelStatus status)
    {
        State = status.State;
        ProgressPercent = Math.Clamp(status.Progress * 100.0, 0.0, 100.0);
        ProgressPercentText = $"{Math.Round(ProgressPercent):0}%";
        DownloadSubtitleKey = SherpaOnnxModelSelector.FormatDownloadSubtitleKey(status);

        ErrorTextKey = status.State switch
        {
            SherpaOnnxModelInstallState.Corrupted => new DynamicLocaleKey(LocaleKey.SherpaOnnxModelSelector_Corrupted),
            SherpaOnnxModelInstallState.DownloadFailed => !string.IsNullOrWhiteSpace(status.ErrorMessage)
                ? new DirectLocaleKey(status.ErrorMessage)
                : new DynamicLocaleKey(LocaleKey.SherpaOnnxModelSelector_ErrorTitle),
            _ => null
        };

        UpdateDerivedFlags();
    }

    private void UpdateDerivedFlags()
    {
        var isBusy = State is
            SherpaOnnxModelInstallState.Downloading or
            SherpaOnnxModelInstallState.Verifying or
            SherpaOnnxModelInstallState.Installing;

        IsBusy = isBusy;
        IsDownloading = State == SherpaOnnxModelInstallState.Downloading;
        IsIndeterminate = State is SherpaOnnxModelInstallState.Verifying or SherpaOnnxModelInstallState.Installing;
        IsInstalled = State == SherpaOnnxModelInstallState.Installed;
        CanDownload = State == SherpaOnnxModelInstallState.NotInstalled;
        CanRetry = State is SherpaOnnxModelInstallState.Corrupted or SherpaOnnxModelInstallState.DownloadFailed;
        CanDelete = !isBusy && State is SherpaOnnxModelInstallState.Installed or SherpaOnnxModelInstallState.Corrupted;
        HasErrorBanner = State is SherpaOnnxModelInstallState.Corrupted or SherpaOnnxModelInstallState.DownloadFailed;
        RetryLabelKey = State == SherpaOnnxModelInstallState.Corrupted
            ? new DynamicLocaleKey(LocaleKey.SherpaOnnxModelSelector_Repair)
            : new DynamicLocaleKey(LocaleKey.SherpaOnnxModelSelector_Retry);
    }
}
