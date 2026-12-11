using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Everywhere.Mods.Speech.Views;

/// <summary>
/// Displays a real-time microphone audio level bar whose green-to-red gradient spans the full track width
/// rather than compressing into the filled segment.
/// </summary>
public sealed class AudioLevelMeter : Control
{
    public static readonly StyledProperty<double> LevelProperty =
        AvaloniaProperty.Register<AudioLevelMeter, double>(nameof(Level));

    public static readonly StyledProperty<IBrush?> TrackBrushProperty =
        AvaloniaProperty.Register<AudioLevelMeter, IBrush?>(nameof(TrackBrush));

    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        AvaloniaProperty.Register<AudioLevelMeter, CornerRadius>(nameof(CornerRadius), new CornerRadius(4));

    private static readonly LinearGradientBrush LevelBrush = new()
    {
        StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#22C55E"), 0.0),
            new GradientStop(Color.Parse("#84CC16"), 0.58),
            new GradientStop(Color.Parse("#F59E0B"), 0.80),
            new GradientStop(Color.Parse("#EF4444"), 1.0)
        }
    };

    private static readonly IBrush FallbackTrackBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));

    static AudioLevelMeter()
    {
        AffectsRender<AudioLevelMeter>(LevelProperty, TrackBrushProperty, CornerRadiusProperty);
    }

    /// <summary>
    /// Gets or sets the current audio level percentage in the range 0 to 100.
    /// </summary>
    public double Level
    {
        get => GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    /// <summary>
    /// Gets or sets the background brush of the unfilled track.
    /// </summary>
    public IBrush? TrackBrush
    {
        get => GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    /// <summary>
    /// Gets or sets the corner radius of the level track and fill indicator.
    /// </summary>
    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var rect = new Rect(Bounds.Size);
        if (rect.Width <= 0 || rect.Height <= 0) return;

        var radius = Math.Min(CornerRadius.TopLeft, rect.Height / 2.0);
        var trackRect = new RoundedRect(rect, radius);
        context.DrawRectangle(TrackBrush ?? FallbackTrackBrush, null, trackRect);

        var normalized = Math.Clamp(Level / 100.0, 0.0, 1.0);
        if (normalized <= 0.001) return;

        var fillWidth = rect.Width * normalized;
        var fillRadius = Math.Min(radius, fillWidth / 2.0);
        var fillRect = new RoundedRect(new Rect(0, 0, fillWidth, rect.Height), fillRadius);

        using var _ = context.PushClip(trackRect);
        using var __ = context.PushClip(fillRect);
        context.DrawRectangle(LevelBrush, null, rect);
    }
}
