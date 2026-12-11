namespace Everywhere.Mods.Speech.Abstractions.Audio;

/// <summary>
/// Captures normalized PCM audio frames from a microphone device.
/// </summary>
public interface IMicrophoneCapture : IAsyncDisposable
{
    /// <summary>
    /// Raised when a new audio frame's RMS level (0..1) is measured.
    /// </summary>
    event Action<float>? AudioLevelChanged;

    /// <summary>
    /// Gets the asynchronous stream of captured audio frames.
    /// </summary>
    IAsyncEnumerable<AudioFrame> Frames { get; }

    /// <summary>
    /// Starts audio capture using the specified format options.
    /// </summary>
    Task StartAsync(MicrophoneCaptureOptions options, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops audio capture and completes <see cref="Frames"/>.
    /// </summary>
    Task StopAsync(CancellationToken cancellationToken = default);
}
