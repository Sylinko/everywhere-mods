namespace Everywhere.Mods.Speech.Abstractions.Audio;

/// <summary>
/// Enumerates input audio devices and creates capture sessions.
/// </summary>
public interface IMicrophoneDeviceManager
{
    /// <summary>
    /// Enumerates currently available microphone capture devices.
    /// </summary>
    IReadOnlyList<MicrophoneDeviceDescriptor> GetInputDevices();

    /// <summary>
    /// Gets the identifier of the system default capture device, or <see langword="null"/> when unavailable.
    /// </summary>
    string? GetDefaultInputDeviceId();

    /// <summary>
    /// Creates a new capture instance targeting <paramref name="deviceId"/> (or default if null).
    /// </summary>
    IMicrophoneCapture CreateCapture(string? deviceId = null, IAudioFrameProcessor? processor = null);
}
