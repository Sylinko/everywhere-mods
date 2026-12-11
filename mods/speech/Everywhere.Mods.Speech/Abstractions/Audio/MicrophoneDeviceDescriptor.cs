namespace Everywhere.Mods.Speech.Abstractions.Audio;

/// <summary>
/// Describes an available audio capture device.
/// </summary>
/// <param name="Id">Opaque backend identifier.</param>
/// <param name="Name">Human-readable device name.</param>
/// <param name="IsDefault">Whether this device is the system default capture device.</param>
public sealed record MicrophoneDeviceDescriptor(
    string Id,
    string Name,
    bool IsDefault
);
