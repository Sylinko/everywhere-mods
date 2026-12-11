using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Everywhere.Mods.Speech.Views;

/// <summary>
/// Renders animated vertical bars driven by microphone RMS audio levels during active recording.
/// </summary>
public sealed class RecordingWaveform : Control
{
    public static readonly StyledProperty<double> AudioLevelProperty =
        AvaloniaProperty.Register<RecordingWaveform, double>(nameof(AudioLevel));

    public static readonly StyledProperty<IBrush?> WaveBrushProperty =
        AvaloniaProperty.Register<RecordingWaveform, IBrush?>(
            nameof(WaveBrush),
            new SolidColorBrush(Color.FromRgb(0xD4, 0x40, 0x54)));

    private const int BarCount = 5;
    private readonly DispatcherTimer _timer;
    private double _phase;
    private double _smoothedLevel;
    private bool _isAttached;

    static RecordingWaveform()
    {
        AffectsRender<RecordingWaveform>(WaveBrushProperty);
    }

    public RecordingWaveform()
    {
        Width = 24;
        Height = 20;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, HandleTick);
    }

    public double AudioLevel
    {
        get => GetValue(AudioLevelProperty);
        set => SetValue(AudioLevelProperty, value);
    }

    public IBrush? WaveBrush
    {
        get => GetValue(WaveBrushProperty);
        set => SetValue(WaveBrushProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        UpdateTimerState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsVisibleProperty)
        {
            UpdateTimerState();
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var brush = WaveBrush;
        if (brush is null || Bounds.Width <= 0 || Bounds.Height <= 0) return;

        var totalWidth = Bounds.Width;
        var totalHeight = Bounds.Height;
        var spacing = 2.0;
        var barWidth = Math.Max(2.0, (totalWidth - spacing * (BarCount - 1)) / BarCount);
        var startX = Math.Max(0.0, (totalWidth - (barWidth * BarCount + spacing * (BarCount - 1))) / 2.0);
        var centerY = totalHeight / 2.0;
        var minHeight = Math.Min(totalHeight * 0.25, 4.0);
        var maxHeight = Math.Max(minHeight + 2.0, totalHeight * 0.9);
        var amplitude = _smoothedLevel > 0.02 ? Math.Clamp(_smoothedLevel, 0.15, 1.0) : 0.35;

        for (var i = 0; i < BarCount; i++)
        {
            var envelope = 1.0 - Math.Abs(i - (BarCount - 1) / 2.0) * 0.22;
            var oscillation = 0.5 + 0.5 * Math.Sin(_phase + i * 0.95);
            var ratio = Math.Clamp(amplitude * envelope * (0.45 + 0.55 * oscillation), 0.1, 1.0);
            var barHeight = minHeight + (maxHeight - minHeight) * ratio;
            var x = startX + i * (barWidth + spacing);
            var y = centerY - barHeight / 2.0;
            var rect = new Rect(x, y, barWidth, barHeight);
            var corner = barWidth / 2.0;
            context.DrawRectangle(brush, null, new RoundedRect(rect, corner));
        }
    }

    private void UpdateTimerState()
    {
        if (_isAttached && IsVisible)
        {
            if (!_timer.IsEnabled) _timer.Start();
        }
        else
        {
            if (_timer.IsEnabled) _timer.Stop();
        }
    }

    private void HandleTick(object? sender, EventArgs e)
    {
        _phase = (_phase + 0.26) % (Math.PI * 2.0);
        var target = Math.Clamp(AudioLevel, 0.0, 1.0);
        _smoothedLevel = _smoothedLevel * 0.6 + target * 0.4;
        InvalidateVisual();
    }
}
