using System.Runtime.InteropServices;
using Everywhere.Mods.Speech.Abstractions.Audio;
using Hexa.NET.MiniAudio;
using Microsoft.Extensions.Logging;

namespace Everywhere.Mods.Speech.Audio;

/// <summary>
/// Enumerates system audio capture devices and creates <see cref="MiniAudioMicrophoneCapture"/> instances.
/// </summary>
internal sealed unsafe class MiniAudioDeviceManager(
    MiniAudioContext audioContext,
    ILoggerFactory loggerFactory
) : IMicrophoneDeviceManager
{
    private readonly ILogger<MiniAudioDeviceManager> _logger = loggerFactory.CreateLogger<MiniAudioDeviceManager>();

    /// <inheritdoc />
    public IReadOnlyList<MicrophoneDeviceDescriptor> GetInputDevices()
    {
        var context = audioContext.TryEnsureInitialized();
        if (context is null) return [];

        MaDeviceInfo* playbackInfos = null;
        MaDeviceInfo* captureInfos = null;
        uint playbackCount = 0;
        uint captureCount = 0;

        var result = MiniAudio.ContextGetDevices(context, &playbackInfos, &playbackCount, &captureInfos, &captureCount);
        if (result != MaResult.Success || captureInfos is null || captureCount == 0)
        {
            if (result != MaResult.Success)
            {
                _logger.LogWarning("Failed to enumerate miniaudio capture devices: {Result}", result);
            }

            return [];
        }

        var devices = new List<MicrophoneDeviceDescriptor>((int)captureCount);
        for (var i = 0; i < (int)captureCount; i++)
        {
            var info = &captureInfos![i];
            var idBytes = new ReadOnlySpan<byte>(&info->Id, sizeof(MaDeviceId));
            var id = Convert.ToHexString(idBytes);
            var name = Marshal.PtrToStringUTF8((nint)(&info->Name_0))?.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                name = $"Microphone {i + 1}";
            }

            devices.Add(new MicrophoneDeviceDescriptor(id, name, info->IsDefault != 0));
        }

        return devices;
    }

    /// <inheritdoc />
    public string? GetDefaultInputDeviceId() =>
        GetInputDevices().FirstOrDefault(device => device.IsDefault)?.Id
        ?? GetInputDevices().FirstOrDefault()?.Id;

    /// <inheritdoc />
    public IMicrophoneCapture CreateCapture(string? deviceId = null, IAudioFrameProcessor? processor = null) =>
        new MiniAudioMicrophoneCapture(
            audioContext,
            deviceId,
            processor ?? new HighPassFilterProcessor(),
            loggerFactory.CreateLogger<MiniAudioMicrophoneCapture>());
}
