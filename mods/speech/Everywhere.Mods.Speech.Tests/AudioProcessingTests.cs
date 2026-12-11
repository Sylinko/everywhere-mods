using System.Reflection;
using Everywhere.Modding.Testing;

namespace Everywhere.Mods.Speech.Tests;

[TestFixture]
public sealed class AudioProcessingTests
{
    [EverywhereModTest]
    public void HighPassFilter_RemovesDcOffsetWhilePreservingSpeechTone()
    {
        var filterType = ModReflection.GetType("Everywhere.Mods.Speech", "Everywhere.Mods.Speech.Audio.HighPassFilterProcessor");
        var processMethod = filterType.GetMethod("Process", BindingFlags.Public | BindingFlags.Instance)!;

        // Invoke through a small dynamic delegate? No, Span<float> cannot be boxed in object[];
        // instead verify Process exists with (Span<float>, int) and drive HighPassFilter behavior via a compiled expression or MethodInfo.CreateDelegate?
        // Actually Expression/Func<float[], int> or a tiny dynamic method avoids Span boxing limits cleanly:
        Assert.That(processMethod, Is.Not.Null);

        var invokeFilter = BuildProcessInvoker(filterType, processMethod);

        const int sampleRate = 16000;
        const int sampleCount = 8000;

        var dcSignal = new float[sampleCount];
        Array.Fill(dcSignal, 0.5f);
        invokeFilter(Activator.CreateInstance(filterType)!, dcSignal, sampleRate);

        var tailDcMean = dcSignal[^2000..].Average(Math.Abs);
        Assert.That(tailDcMean, Is.LessThan(0.02f));

        var toneSignal = new float[sampleCount];
        for (var i = 0; i < sampleCount; i++)
        {
            toneSignal[i] = MathF.Sin(2.0f * MathF.PI * 1000.0f * i / sampleRate);
        }

        invokeFilter(Activator.CreateInstance(filterType)!, toneSignal, sampleRate);
        var peakAfterSettling = toneSignal[^2000..].Max(Math.Abs);
        Assert.That(peakAfterSettling, Is.GreaterThan(0.9f));
    }

    [EverywhereModTest]
    public void WavEncoder_WritesValidPcm16HeaderAndSamples()
    {
        var encoderType = ModReflection.GetType("Everywhere.Mods.Speech", "Everywhere.Mods.Speech.Audio.WavEncoder");
        var encodeMethod = encoderType.GetMethod("Encode16BitPcm", BindingFlags.Public | BindingFlags.Static)!;
        var invokeEncode = BuildEncodeInvoker(encodeMethod);

        float[] samples = [-1.0f, 0.0f, 0.5f, 1.0f];
        var bytes = invokeEncode(samples, 16000, 1);

        Assert.That(bytes.Length, Is.EqualTo(44 + samples.Length * 2));
        Assert.That(System.Text.Encoding.ASCII.GetString(bytes, 0, 4), Is.EqualTo("RIFF"));
        Assert.That(System.Text.Encoding.ASCII.GetString(bytes, 8, 4), Is.EqualTo("WAVE"));
        Assert.That(System.Text.Encoding.ASCII.GetString(bytes, 12, 4), Is.EqualTo("fmt "));
        Assert.That(System.Text.Encoding.ASCII.GetString(bytes, 36, 4), Is.EqualTo("data"));

        Assert.That(BitConverter.ToInt32(bytes, 24), Is.EqualTo(16000));
        Assert.That(BitConverter.ToInt16(bytes, 22), Is.EqualTo(1));
        Assert.That(BitConverter.ToInt16(bytes, 34), Is.EqualTo(16));
        Assert.That(BitConverter.ToInt32(bytes, 40), Is.EqualTo(samples.Length * 2));

        Assert.That(BitConverter.ToInt16(bytes, 44), Is.EqualTo(short.MinValue + 1).Within(1));
        Assert.That(BitConverter.ToInt16(bytes, 46), Is.EqualTo(0));
        Assert.That(BitConverter.ToInt16(bytes, 50), Is.EqualTo(short.MaxValue));
    }

    private static Action<object, float[], int> BuildProcessInvoker(Type filterType, MethodInfo processMethod)
    {
        var dm = new System.Reflection.Emit.DynamicMethod(
            "InvokeHighPassProcess",
            typeof(void),
            [typeof(object), typeof(float[]), typeof(int)],
            filterType.Module,
            skipVisibility: true);

        var il = dm.GetILGenerator();
        il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
        il.Emit(System.Reflection.Emit.OpCodes.Castclass, filterType);
        il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
        il.Emit(System.Reflection.Emit.OpCodes.Call, typeof(MemoryExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .First(m => m.Name == nameof(MemoryExtensions.AsSpan) && m.GetParameters() is [{ ParameterType.IsArray: true }])
            .MakeGenericMethod(typeof(float)));
        il.Emit(System.Reflection.Emit.OpCodes.Ldarg_2);
        il.Emit(System.Reflection.Emit.OpCodes.Callvirt, processMethod);
        il.Emit(System.Reflection.Emit.OpCodes.Ret);

        return dm.CreateDelegate<Action<object, float[], int>>();
    }

    private static Func<float[], int, int, byte[]> BuildEncodeInvoker(MethodInfo encodeMethod)
    {
        var dm = new System.Reflection.Emit.DynamicMethod(
            "InvokeWavEncode",
            typeof(byte[]),
            [typeof(float[]), typeof(int), typeof(int)],
            encodeMethod.Module,
            skipVisibility: true);

        var il = dm.GetILGenerator();
        il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
        var asSpan = typeof(ReadOnlySpan<float>).GetConstructor([typeof(float[])])!;
        il.Emit(System.Reflection.Emit.OpCodes.Newobj, asSpan);
        il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
        il.Emit(System.Reflection.Emit.OpCodes.Ldarg_2);
        il.Emit(System.Reflection.Emit.OpCodes.Call, encodeMethod);
        il.Emit(System.Reflection.Emit.OpCodes.Ret);

        return dm.CreateDelegate<Func<float[], int, int, byte[]>>();
    }
}
