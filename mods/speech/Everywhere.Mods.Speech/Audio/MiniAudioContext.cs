using System.Runtime.InteropServices;
using Hexa.NET.MiniAudio;
using Microsoft.Extensions.Logging;

namespace Everywhere.Mods.Speech.Audio;

/// <summary>
/// Owns a lazily initialized native <c>ma_context</c> shared across device enumeration and capture sessions.
/// </summary>
internal sealed unsafe class MiniAudioContext(ILogger logger) : IDisposable
{
    // Hexa.NET.MiniAudio generates MaContext from Windows headers (720 bytes), while native
    // libminiaudio requires up to 1024 bytes on linux-x64 and 1056 bytes on linux-arm64.
    // Treat MaContext* as an opaque handle with generous headroom across all platforms.
    private const nuint MinNativeContextBufferSize = 2048;

    private readonly Lock _gate = new();
    private MaContext* _context;
    private bool _isDisposed;

    internal MaContext* EnsureInitialized()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_context is not null) return _context;

            MiniAudioLoader.EnsureLoaded();

            var bufferSize = Math.Max((nuint)sizeof(MaContext), MinNativeContextBufferSize);
            var context = (MaContext*)NativeMemory.AllocZeroed(bufferSize);
            try
            {
                var config = MiniAudio.ContextConfigInit();
                var result = MiniAudio.ContextInit(null, 0, &config, context);
                if (result != MaResult.Success)
                {
                    throw new InvalidOperationException($"Failed to initialize miniaudio context: {result}.");
                }

                _context = context;
                return _context;
            }
            catch
            {
                NativeMemory.Free(context);
                throw;
            }
        }
    }

    internal MaContext* TryEnsureInitialized()
    {
        try
        {
            return EnsureInitialized();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to initialize miniaudio audio context.");
            return null;
        }
    }

    public void Dispose()
    {
        MaContext* context;
        lock (_gate)
        {
            if (_isDisposed) return;

            _isDisposed = true;
            context = _context;
            _context = null;
        }

        if (context is not null)
        {
            try
            {
                _ = MiniAudio.ContextUninit(context);
            }
            finally
            {
                NativeMemory.Free(context);
            }
        }

        MiniAudioLoader.UnregisterInterceptor();
    }
}
