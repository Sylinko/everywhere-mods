namespace Everywhere.Mods.Speech.Abstractions.Audio;

/// <summary>
/// Applies lightweight in-place DSP preprocessing to captured audio samples.
/// </summary>
public interface IAudioFrameProcessor
{
    /// <summary>
    /// Processes interleaved float32 samples in place.
    /// </summary>
    void Process(Span<float> samples, int sampleRate);

    /// <summary>
    /// Resets internal filter state between capture sessions.
    /// </summary>
    void Reset();
}
