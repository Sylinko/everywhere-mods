using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Everywhere.Mods.Speech.Abstractions.Audio;
using Hexa.NET.MiniAudio;
using Microsoft.Extensions.Logging;
using ZLinq;

namespace Everywhere.Mods.Speech.Audio;

/// <summary>
/// Captures 16 kHz normalized mono float32 audio frames using <c>miniaudio</c>'s native resampler
/// and channel converter, computing per-frame RMS levels for UI visualization.
/// </summary>
internal sealed class MiniAudioMicrophoneCapture(
    MiniAudioContext audioContext,
    string? defaultDeviceId,
    IAudioFrameProcessor? processor,
    ILogger<MiniAudioMicrophoneCapture> logger
) : IMicrophoneCapture
{
    private const int ChannelCapacity = 32;

    // Hexa.NET.MiniAudio generates MaDevice from Windows headers (3312 bytes), whereas native
    // libminiaudio requires 3944 bytes on macOS, 3776 bytes on linux-x64, and 3832 bytes on
    // linux-arm64; allocating only sizeof(MaDevice) overflows and corrupts CoreAudio's stopEvent mutex.
    private const nuint MinNativeDeviceBufferSize = 8192;

    private readonly Channel<AudioFrame> _frames = Channel.CreateBounded<AudioFrame>(
        new BoundedChannelOptions(ChannelCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });

    private readonly Lock _lifecycleGate = new();
    private unsafe MaDevice* _device;
    private unsafe MaDeviceId* _pinnedDeviceId;
    private MaDeviceDataProc? _dataProc;
    private int _sampleRate = 16000;
    private int _channels = 1;
    private long _totalCapturedSamples;
    private int _isStarted;
    private int _isStopping;
    private int _isDisposed;

    /// <inheritdoc />
    public event Action<float>? AudioLevelChanged;

    /// <inheritdoc />
    public IAsyncEnumerable<AudioFrame> Frames => ReadFramesAsync();

    /// <inheritdoc />
    public Task StartAsync(MicrophoneCaptureOptions options, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _isDisposed) != 0, this);
        if (Interlocked.Exchange(ref _isStarted, 1) != 0) return Task.CompletedTask;

        Volatile.Write(ref _isStopping, 0);
        return Task.Run(() => StartDevice(options, cancellationToken), CancellationToken.None);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        Volatile.Write(ref _isStopping, 1);
        if (Volatile.Read(ref _isStarted) == 0)
        {
            _frames.Writer.TryComplete();
            return Task.CompletedTask;
        }

        return Task.Run(StopDevice, CancellationToken.None);
    }

    private unsafe void StartDevice(MicrophoneCaptureOptions options, CancellationToken cancellationToken)
    {
        lock (_lifecycleGate)
        {
            if (Volatile.Read(ref _isDisposed) != 0 || Volatile.Read(ref _isStopping) != 0)
            {
                Interlocked.Exchange(ref _isStarted, 0);
                return;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                Interlocked.Exchange(ref _isStarted, 0);
                cancellationToken.ThrowIfCancellationRequested();
            }

            processor?.Reset();
            _totalCapturedSamples = 0;

            var context = audioContext.EnsureInitialized();
            _sampleRate = options.SampleRate > 0 ? options.SampleRate : 16000;
            _channels = options.Channels > 0 ? options.Channels : 1;
            var periodFrames = options.PeriodSizeInFrames > 0 ? options.PeriodSizeInFrames : 320;

            var config = MiniAudio.DeviceConfigInit(MaDeviceType.Capture);
            config.SampleRate = (uint)_sampleRate;
            config.PeriodSizeInFrames = (uint)periodFrames;
            config.Capture.Format = MaFormat.F32;
            config.Capture.Channels = (uint)_channels;

            var effectiveDeviceId = string.IsNullOrWhiteSpace(options.DeviceId) ? defaultDeviceId : options.DeviceId;
            if (TryAllocateDeviceId(effectiveDeviceId, out var deviceIdPtr))
            {
                _pinnedDeviceId = deviceIdPtr;
                config.Capture.PDeviceID = deviceIdPtr;
            }

            _dataProc = HandleAudioCallback;
            config.DataCallback = (void*)Marshal.GetFunctionPointerForDelegate(_dataProc);

            var bufferSize = Math.Max((nuint)sizeof(MaDevice), MinNativeDeviceBufferSize);
            var device = (MaDevice*)NativeMemory.AllocZeroed(bufferSize);
            try
            {
                var initResult = MiniAudio.DeviceInit(context, &config, device);
                if (initResult != MaResult.Success && _pinnedDeviceId is not null)
                {
                    logger.LogWarning(
                        "Failed to open capture device '{DeviceId}' ({Result}); falling back to system default.",
                        effectiveDeviceId,
                        initResult);
                    NativeMemory.Free(_pinnedDeviceId);
                    _pinnedDeviceId = null;
                    config.Capture.PDeviceID = null;
                    initResult = MiniAudio.DeviceInit(context, &config, device);
                }

                if (initResult != MaResult.Success)
                {
                    throw new InvalidOperationException($"Failed to initialize microphone capture device: {initResult}.");
                }

                var startResult = MiniAudio.DeviceStart(device);
                if (startResult != MaResult.Success)
                {
                    MiniAudio.DeviceUninit(device);
                    throw new InvalidOperationException($"Failed to start microphone capture device: {startResult}.");
                }

                _device = device;
            }
            catch
            {
                NativeMemory.Free(device);
                if (_pinnedDeviceId is not null)
                {
                    NativeMemory.Free(_pinnedDeviceId);
                    _pinnedDeviceId = null;
                }

                _dataProc = null;
                Interlocked.Exchange(ref _isStarted, 0);
                throw;
            }
        }
    }

    private unsafe void StopDevice()
    {
        MaDevice* device;
        MaDeviceId* deviceId;
        lock (_lifecycleGate)
        {
            device = _device;
            _device = null;
            deviceId = _pinnedDeviceId;
            _pinnedDeviceId = null;
            Interlocked.Exchange(ref _isStarted, 0);
        }

        try
        {
            if (device is not null)
            {
                try
                {
                    _ = MiniAudio.DeviceStop(device);
                }
                finally
                {
                    MiniAudio.DeviceUninit(device);
                    NativeMemory.Free(device);
                }
            }
        }
        finally
        {
            if (deviceId is not null)
            {
                NativeMemory.Free(deviceId);
            }

            _dataProc = null;
            _frames.Writer.TryComplete();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0) return;
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private void HandleAudioCallback(MaDevice* pDevice, void* pOutput, void* pInput, uint frameCount)
    {
        if (Volatile.Read(ref _isStopping) != 0 || pInput is null || frameCount == 0) return;

        var sampleCount = checked((int)(frameCount * (uint)_channels));
        var samples = new float[sampleCount];
        new ReadOnlySpan<float>(pInput, sampleCount).CopyTo(samples);

        processor?.Process(samples, _sampleRate);

        var sumSquares = samples.AsValueEnumerable().Aggregate(0d, (current, sample) => current + sample * sample);
        var rms = Math.Clamp(MathF.Sqrt((float)(sumSquares / samples.Length)), 0.0f, 1.0f);
        var totalSamples = Interlocked.Add(ref _totalCapturedSamples, samples.Length);
        var timestamp = TimeSpan.FromSeconds((double)totalSamples / (_sampleRate * _channels));

        try
        {
            AudioLevelChanged?.Invoke(rms);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Audio level observer threw during capture callback.");
        }

        _frames.Writer.TryWrite(new AudioFrame(_sampleRate, _channels, samples, rms, timestamp));
    }

    private static bool TryAllocateDeviceId(string? deviceIdHex, out MaDeviceId* pointer)
    {
        pointer = null;
        if (string.IsNullOrWhiteSpace(deviceIdHex)) return false;

        try
        {
            var bytes = Convert.FromHexString(deviceIdHex.Trim());
            if (bytes.Length != sizeof(MaDeviceId)) return false;

            pointer = (MaDeviceId*)NativeMemory.AllocZeroed((nuint)sizeof(MaDeviceId));
            bytes.CopyTo(new Span<byte>(pointer, sizeof(MaDeviceId)));
            return true;
        }
        catch (FormatException)
        {
            if (pointer is not null)
            {
                NativeMemory.Free(pointer);
                pointer = null;
            }

            return false;
        }
    }

    private async IAsyncEnumerable<AudioFrame> ReadFramesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        await foreach (var frame in _frames.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return frame;
        }
    }
}
