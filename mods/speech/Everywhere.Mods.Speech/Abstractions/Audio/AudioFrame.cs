namespace Everywhere.Mods.Speech.Abstractions.Audio;

/// <summary>
/// Represents a single normalized PCM audio chunk produced by microphone capture.
/// </summary>
/// <param name="SampleRate">Sample rate in Hertz.</param>
/// <param name="Channels">Number of interleaved channels.</param>
/// <param name="Samples">Normalized float32 samples in [-1, 1].</param>
/// <param name="RmsLevel">Computed RMS amplitude in [0, 1].</param>
/// <param name="Timestamp">Optional elapsed capture timestamp.</param>
public readonly record struct AudioFrame(
    int SampleRate,
    int Channels,
    ReadOnlyMemory<float> Samples,
    float RmsLevel,
    TimeSpan? Timestamp = null
);
