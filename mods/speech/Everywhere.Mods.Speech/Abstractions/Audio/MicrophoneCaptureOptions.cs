namespace Everywhere.Mods.Speech.Abstractions.Audio;

/// <summary>
/// Configures target sample format for microphone capture.
/// </summary>
/// <param name="DeviceId">Optional device identifier, or <see langword="null"/> for the default device.</param>
/// <param name="SampleRate">Target sample rate in Hertz.</param>
/// <param name="Channels">Target channel count.</param>
/// <param name="PeriodSizeInFrames">Preferred capture callback period in frames.</param>
public sealed record MicrophoneCaptureOptions(
    string? DeviceId = null,
    int SampleRate = 16000,
    int Channels = 1,
    int PeriodSizeInFrames = 320
);
