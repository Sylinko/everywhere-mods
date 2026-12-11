using System.Buffers.Binary;
using System.Text;

namespace Everywhere.Mods.Speech.Audio;

/// <summary>
/// Encodes normalized float32 PCM samples into standard 16-bit PCM RIFF/WAV bytes.
/// </summary>
public static class WavEncoder
{
    private const int HeaderSize = 44;

    /// <summary>
    /// Encodes <paramref name="samples"/> into a 16-bit signed PCM WAV byte array.
    /// </summary>
    public static byte[] Encode16BitPcm(ReadOnlySpan<float> samples, int sampleRate, int channels = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);

        var dataByteCount = checked(samples.Length * sizeof(short));
        var buffer = new byte[HeaderSize + dataByteCount];
        var span = buffer.AsSpan();

        Encoding.ASCII.GetBytes("RIFF", span[0..4]);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..8], 36 + dataByteCount);
        Encoding.ASCII.GetBytes("WAVE", span[8..12]);
        Encoding.ASCII.GetBytes("fmt ", span[12..16]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..20], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..22], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..24], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..28], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..32], sampleRate * channels * sizeof(short));
        BinaryPrimitives.WriteInt16LittleEndian(span[32..34], (short)(channels * sizeof(short)));
        BinaryPrimitives.WriteInt16LittleEndian(span[34..36], 16);
        Encoding.ASCII.GetBytes("data", span[36..40]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..44], dataByteCount);

        var pcmSpan = span[HeaderSize..];
        for (var i = 0; i < samples.Length; i++)
        {
            var clamped = Math.Clamp(samples[i], -1.0f, 1.0f);
            var quantized = (short)MathF.Round(clamped * short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(pcmSpan.Slice(i * sizeof(short), sizeof(short)), quantized);
        }

        return buffer;
    }
}
