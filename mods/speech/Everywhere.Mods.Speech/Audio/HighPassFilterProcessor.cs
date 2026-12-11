using Everywhere.Mods.Speech.Abstractions.Audio;

namespace Everywhere.Mods.Speech.Audio;

/// <summary>
/// Zero-allocation first-order 80 Hz high-pass filter that removes DC offset and low-frequency rumble
/// while preserving vocal formants for speech recognition.
/// </summary>
public sealed class HighPassFilterProcessor : IAudioFrameProcessor
{
    private const float CutoffFrequencyHz = 80.0f;

    private float _prevInput;
    private float _prevOutput;

    /// <inheritdoc />
    public void Process(Span<float> samples, int sampleRate)
    {
        if (samples.IsEmpty || sampleRate <= 0) return;

        var dt = 1.0f / sampleRate;
        var rc = 1.0f / (2.0f * MathF.PI * CutoffFrequencyHz);
        var alpha = rc / (rc + dt);

        var prevInput = _prevInput;
        var prevOutput = _prevOutput;

        for (var i = 0; i < samples.Length; i++)
        {
            var input = samples[i];
            var output = alpha * (prevOutput + input - prevInput);
            samples[i] = output;
            prevInput = input;
            prevOutput = output;
        }

        _prevInput = prevInput;
        _prevOutput = prevOutput;
    }

    /// <inheritdoc />
    public void Reset()
    {
        _prevInput = 0;
        _prevOutput = 0;
    }
}
