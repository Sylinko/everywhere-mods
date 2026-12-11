using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Hexa.NET.MiniAudio;
using HexaGen.Runtime;

namespace Everywhere.Mods.Speech.Audio;

/// <summary>
/// Routes <c>HexaGen.Runtime.LibraryLoader</c> through <see cref="NativeLibrary.TryLoad(string, Assembly, DllImportSearchPath?, out nint)"/>
/// on <c>Hexa.NET.MiniAudio</c>'s assembly so collectible mod load contexts resolve and free <c>miniaudio</c> cleanly.
/// </summary>
internal static class MiniAudioLoader
{
    private static readonly Lock Gate = new();
    private static readonly Assembly MiniAudioAssembly = typeof(MaResult).Assembly;
    private static bool _isInitialized;

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (_isInitialized) return;

            LibraryLoader.InterceptLibraryLoad += HandleInterceptLibraryLoad;
            try
            {
                InitializeMiniAudioType();
                _isInitialized = true;
            }
            catch
            {
                LibraryLoader.InterceptLibraryLoad -= HandleInterceptLibraryLoad;
                throw;
            }
        }
    }

    internal static void UnregisterInterceptor()
    {
        lock (Gate)
        {
            if (!_isInitialized) return;

            LibraryLoader.InterceptLibraryLoad -= HandleInterceptLibraryLoad;
            _isInitialized = false;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InitializeMiniAudioType()
    {
        _ = MiniAudio.ContextConfigInit();
    }

    private static bool HandleInterceptLibraryLoad(string libraryName, out nint handle)
    {
        if (libraryName.Contains("miniaudio", StringComparison.OrdinalIgnoreCase) &&
            NativeLibrary.TryLoad(libraryName, MiniAudioAssembly, null, out handle))
        {
            return true;
        }

        handle = nint.Zero;
        return false;
    }
}
