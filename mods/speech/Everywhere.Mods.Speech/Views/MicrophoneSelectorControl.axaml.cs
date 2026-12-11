using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Everywhere.Extensions;
using Everywhere.I18N;
using Everywhere.Mods.Speech.Abstractions;
using Everywhere.Mods.Speech.Abstractions.Audio;
using Everywhere.Mods.Speech.Audio;
using Everywhere.Mods.Speech.Configuration;
using Everywhere.Mods.Speech.I18N;
using Tabler.Avalonia;

namespace Everywhere.Mods.Speech.Views;

/// <summary>
/// Settings control for selecting a microphone input device and verifying capture levels live.
/// Automatically explains system-managed capture when the active engine does not use MiniAudio capture.
/// </summary>
public partial class MicrophoneSelectorControl : UserControl
{
    private static readonly Uri SoundSettingsUri = new("ms-settings:sound");

    public static readonly DirectProperty<MicrophoneSelectorControl, bool> IsTestingProperty =
        AvaloniaProperty.RegisterDirect<MicrophoneSelectorControl, bool>(
            nameof(IsTesting),
            o => o.IsTesting);

    public static readonly DirectProperty<MicrophoneSelectorControl, double> TestAudioLevelProperty =
        AvaloniaProperty.RegisterDirect<MicrophoneSelectorControl, double>(
            nameof(TestAudioLevel),
            o => o.TestAudioLevel);

    public static readonly DirectProperty<MicrophoneSelectorControl, IDynamicLocaleKey?> TestButtonLabelKeyProperty =
        AvaloniaProperty.RegisterDirect<MicrophoneSelectorControl, IDynamicLocaleKey?>(
            nameof(TestButtonLabelKey),
            o => o.TestButtonLabelKey);

    public static readonly DirectProperty<MicrophoneSelectorControl, TablerIconKind> TestButtonIconProperty =
        AvaloniaProperty.RegisterDirect<MicrophoneSelectorControl, TablerIconKind>(
            nameof(TestButtonIcon),
            o => o.TestButtonIcon);

    private readonly SpeechSettings _settings;
    private readonly IMicrophoneDeviceManager? _audioDevices;
    private readonly ILauncher? _launcher;

    private bool _isAttached;
    private bool _isUpdatingSelection;
    private bool _isTesting;
    private double _testAudioLevel;
    private IDynamicLocaleKey? _testButtonLabelKey = new DynamicLocaleKey(LocaleKey.MicrophoneSelector_Test_Start);
    private TablerIconKind _testButtonIcon = TablerIconKind.Waveform;
    private IMicrophoneCapture? _testCapture;
    private CancellationTokenSource? _testCts;

    public MicrophoneSelectorControl() : this(new SpeechSettings(), null, null)
    {
    }

    internal MicrophoneSelectorControl(
        SpeechSettings settings,
        IMicrophoneDeviceManager? audioDevices,
        ILauncher? launcher = null
    )
    {
        _settings = settings;
        _audioDevices = audioDevices;
        _launcher = launcher;
        InitializeComponent();
        RefreshDevices();
        UpdateEngineCaptureAvailability();
    }

    public bool IsTesting
    {
        get => _isTesting;
        private set => SetAndRaise(IsTestingProperty, ref _isTesting, value);
    }

    public double TestAudioLevel
    {
        get => _testAudioLevel;
        private set => SetAndRaise(TestAudioLevelProperty, ref _testAudioLevel, value);
    }

    public IDynamicLocaleKey? TestButtonLabelKey
    {
        get => _testButtonLabelKey;
        private set => SetAndRaise(TestButtonLabelKeyProperty, ref _testButtonLabelKey, value);
    }

    public TablerIconKind TestButtonIcon
    {
        get => _testButtonIcon;
        private set => SetAndRaise(TestButtonIconProperty, ref _testButtonIcon, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_isAttached)
        {
            _isAttached = true;
            _settings.PropertyChanged += HandleSettingsPropertyChanged;
            SpeechRecognitionRegistry.EnginesChanged += HandleEnginesChanged;
        }

        RefreshDevices();
        UpdateEngineCaptureAvailability();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_isAttached)
        {
            _isAttached = false;
            _settings.PropertyChanged -= HandleSettingsPropertyChanged;
            SpeechRecognitionRegistry.EnginesChanged -= HandleEnginesChanged;
        }

        StopTestCaptureAsync().Detach();
        DeviceComboBox.ItemsSource = null;
        DataContext = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void HandleSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SpeechSettings.SelectedEngineId)) return;

        Dispatcher.UIThread.Post(UpdateEngineCaptureAvailability);
    }

    private void HandleEnginesChanged(object? sender, EventArgs e)
    {
        if (Application.Current is not null && !Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(UpdateEngineCaptureAvailability);
            return;
        }

        UpdateEngineCaptureAvailability();
    }

    private void UpdateEngineCaptureAvailability()
    {
        var activeEngine = ResolveActiveEngine();
        var isExternalCapture = activeEngine is null ||
            activeEngine.Descriptor.Capabilities.HasFlag(SpeechRecognitionCapabilities.ExternalAudioCapture);

        DeviceComboBox.IsEnabled = isExternalCapture;
        RefreshButton.IsEnabled = isExternalCapture;
        TestButton.IsEnabled = isExternalCapture && _audioDevices is not null;
        SystemManagedNoticePanel.IsVisible = !isExternalCapture;
        OpenSoundSettingsButton.IsVisible = !isExternalCapture && _launcher is not null && OperatingSystem.IsWindows();

        if (!isExternalCapture && IsTesting)
        {
            StopTestCaptureAsync().Detach();
        }
    }

    private ISpeechRecognitionEngine? ResolveActiveEngine()
    {
        var engines = SpeechRecognitionRegistry.Engines;
        if (engines.Count == 0) return null;

        if (!string.IsNullOrWhiteSpace(_settings.SelectedEngineId) &&
            engines.FirstOrDefault(e => string.Equals(e.Id, _settings.SelectedEngineId, StringComparison.OrdinalIgnoreCase)) is { } selected)
        {
            return selected;
        }

        return engines.FirstOrDefault(static e => e.IsSupported) ?? engines[0];
    }

    private void RefreshDevices()
    {
        _isUpdatingSelection = true;
        try
        {
            var options = new List<MicrophoneOption>
            {
                new(null, new DynamicLocaleKey(LocaleKey.MicrophoneSelector_SystemDefault))
            };

            if (_audioDevices is not null)
            {
                var devices = _audioDevices.GetInputDevices();
                foreach (var device in devices)
                {
                    options.Add(new MicrophoneOption(device.Id, new DirectLocaleKey(device.Name)));
                }
            }

            DeviceComboBox.ItemsSource = options;
            DeviceComboBox.SelectedItem = options.FirstOrDefault(
                o => string.Equals(o.DeviceId, _settings.MicrophoneDeviceId, StringComparison.OrdinalIgnoreCase))
                ?? options[0];
        }
        finally
        {
            _isUpdatingSelection = false;
        }
    }

    private void HandleSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingSelection || DeviceComboBox.SelectedItem is not MicrophoneOption option) return;

        _settings.MicrophoneDeviceId = option.DeviceId;
        if (IsTesting)
        {
            RestartTestCaptureAsync().Detach();
        }
    }

    private void HandleRefreshClick(object? sender, RoutedEventArgs e) => RefreshDevices();

    private void HandleTestClick(object? sender, RoutedEventArgs e)
    {
        if (IsTesting)
        {
            StopTestCaptureAsync().Detach();
        }
        else
        {
            StartTestCaptureAsync().Detach();
        }
    }

    private void HandleOpenSoundSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (_launcher is null || !OperatingSystem.IsWindows()) return;

        _launcher.LaunchUriAsync(SoundSettingsUri).Detach();
    }

    private async Task RestartTestCaptureAsync()
    {
        await StopTestCaptureAsync().ConfigureAwait(true);
        await StartTestCaptureAsync().ConfigureAwait(true);
    }

    private async Task StartTestCaptureAsync()
    {
        if (_audioDevices is null || IsTesting) return;

        var cts = new CancellationTokenSource();
        IMicrophoneCapture? capture = null;

        try
        {
            IsTesting = true;
            TestAudioLevel = 0;
            TestButtonLabelKey = new DynamicLocaleKey(LocaleKey.MicrophoneSelector_Test_Stop);
            TestButtonIcon = TablerIconKind.Square;

            capture = _audioDevices.CreateCapture(_settings.MicrophoneDeviceId, new HighPassFilterProcessor());
            _testCapture = capture;
            _testCts = cts;

            capture.AudioLevelChanged += HandleTestAudioLevelChanged;
            await capture.StartAsync(new MicrophoneCaptureOptions(), cts.Token).ConfigureAwait(true);

            await foreach (var _ in capture.Frames.WithCancellation(cts.Token).ConfigureAwait(false))
            {
                // Drain frames while measuring live RMS level.
            }
        }
        catch (OperationCanceledException)
        {
            // Normal test stop.
        }
        finally
        {
            if (capture is not null)
            {
                capture.AudioLevelChanged -= HandleTestAudioLevelChanged;
                await capture.DisposeAsync().ConfigureAwait(false);
            }

            if (ReferenceEquals(_testCapture, capture)) _testCapture = null;
            if (ReferenceEquals(_testCts, cts)) _testCts = null;
            cts.Dispose();

            Dispatcher.UIThread.Post(() =>
            {
                IsTesting = false;
                TestAudioLevel = 0;
                TestButtonLabelKey = new DynamicLocaleKey(LocaleKey.MicrophoneSelector_Test_Start);
                TestButtonIcon = TablerIconKind.Waveform;
            });
        }
    }

    private async Task StopTestCaptureAsync()
    {
        var cts = _testCts;
        var capture = _testCapture;
        if (cts is null && capture is null) return;

        try
        {
            if (capture is not null)
            {
                await capture.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch
        {
            // Ignore teardown errors.
        }

        if (cts is not null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }
    }

    private void HandleTestAudioLevelChanged(float rms)
    {
        var percent = Math.Clamp(rms * 450.0, 0.0, 100.0);
        Dispatcher.UIThread.Post(() => TestAudioLevel = percent);
    }
}

internal sealed record MicrophoneOption(string? DeviceId, IDynamicLocaleKey DisplayNameKey);
