using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Everywhere.I18N;
using Everywhere.Interop;
using Everywhere.Mods.Speech.Abstractions;
using Everywhere.Mods.Speech.I18N;

namespace Everywhere.Mods.Speech.Views;

/// <summary>
/// Inline microphone button displaying speech recognition status, audio waveform, and shortcut tooltip.
/// </summary>
public partial class SpeechRecognitionButton : UserControl
{
    public static readonly StyledProperty<SpeechRecognitionStatus> StatusProperty =
        AvaloniaProperty.Register<SpeechRecognitionButton, SpeechRecognitionStatus>(
            nameof(Status),
            SpeechRecognitionStatus.Standby);

    public static readonly StyledProperty<double> AudioLevelProperty =
        AvaloniaProperty.Register<SpeechRecognitionButton, double>(nameof(AudioLevel));

    public static readonly StyledProperty<KeyboardShortcut> ShortcutProperty =
        AvaloniaProperty.Register<SpeechRecognitionButton, KeyboardShortcut>(nameof(Shortcut));

    public static readonly StyledProperty<ICommand?> CommandProperty =
        AvaloniaProperty.Register<SpeechRecognitionButton, ICommand?>(nameof(Command));

    public static readonly StyledProperty<bool> IsCompactProperty =
        AvaloniaProperty.Register<SpeechRecognitionButton, bool>(nameof(IsCompact));

    public static readonly DirectProperty<SpeechRecognitionButton, IDynamicLocaleKey?> StatusToolTipKeyProperty =
        AvaloniaProperty.RegisterDirect<SpeechRecognitionButton, IDynamicLocaleKey?>(
            nameof(StatusToolTipKey),
            o => o.StatusToolTipKey);

    private IDynamicLocaleKey? _statusToolTipKey = new DynamicLocaleKey(LocaleKey.SpeechRecognitionButton_Start_ToolTip);

    public SpeechRecognitionButton()
    {
        InitializeComponent();
        UpdateVisualState();
    }

    public SpeechRecognitionStatus Status
    {
        get => GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    public double AudioLevel
    {
        get => GetValue(AudioLevelProperty);
        set => SetValue(AudioLevelProperty, value);
    }

    public KeyboardShortcut Shortcut
    {
        get => GetValue(ShortcutProperty);
        set => SetValue(ShortcutProperty, value);
    }

    public ICommand? Command
    {
        get => GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    public bool IsCompact
    {
        get => GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    public IDynamicLocaleKey? StatusToolTipKey
    {
        get => _statusToolTipKey;
        private set => SetAndRaise(StatusToolTipKeyProperty, ref _statusToolTipKey, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == StatusProperty || change.Property == IsCompactProperty)
        {
            UpdateVisualState();
        }
    }

    private void UpdateVisualState()
    {
        if (PART_Button is null) return;

        var size = IsCompact ? 15.0 : 18.0;
        PART_MicIcon.Size = size;
        PART_Loading.Width = size;
        PART_Loading.Height = size;
        PART_Waveform.Height = IsCompact ? 16.0 : 20.0;

        switch (Status)
        {
            case SpeechRecognitionStatus.NotAvailable:
                IsVisible = false;
                PART_Button.IsEnabled = false;
                PART_MicIcon.IsVisible = true;
                PART_Loading.IsVisible = false;
                PART_Waveform.IsVisible = false;
                break;

            case SpeechRecognitionStatus.Standby:
                IsVisible = true;
                PART_Button.IsEnabled = true;
                PART_MicIcon.IsVisible = true;
                PART_Loading.IsVisible = false;
                PART_Waveform.IsVisible = false;
                StatusToolTipKey = new DynamicLocaleKey(LocaleKey.SpeechRecognitionButton_Start_ToolTip);
                break;

            case SpeechRecognitionStatus.Starting:
                IsVisible = true;
                PART_Button.IsEnabled = false;
                PART_MicIcon.IsVisible = false;
                PART_Loading.IsVisible = true;
                PART_Waveform.IsVisible = false;
                StatusToolTipKey = new DynamicLocaleKey(LocaleKey.SpeechRecognitionButton_Start_ToolTip);
                break;

            case SpeechRecognitionStatus.Recording:
                IsVisible = true;
                PART_Button.IsEnabled = true;
                PART_MicIcon.IsVisible = false;
                PART_Loading.IsVisible = false;
                PART_Waveform.IsVisible = true;
                StatusToolTipKey = new DynamicLocaleKey(LocaleKey.SpeechRecognitionButton_Stop_ToolTip);
                break;

            case SpeechRecognitionStatus.Transcribing:
                IsVisible = true;
                PART_Button.IsEnabled = false;
                PART_MicIcon.IsVisible = false;
                PART_Loading.IsVisible = true;
                PART_Waveform.IsVisible = false;
                StatusToolTipKey = new DynamicLocaleKey(LocaleKey.SpeechRecognitionButton_Transcribing_ToolTip);
                break;
        }
    }
}
