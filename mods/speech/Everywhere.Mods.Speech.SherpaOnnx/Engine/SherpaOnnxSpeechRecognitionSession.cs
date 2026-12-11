using System.Runtime.CompilerServices;
using Everywhere.Mods.Speech.Abstractions;
using Everywhere.Mods.Speech.Abstractions.Audio;
using Everywhere.Mods.Speech.SherpaOnnx.Models;
using Microsoft.Extensions.Logging;
using SherpaOnnx;

namespace Everywhere.Mods.Speech.SherpaOnnx.Engine;

/// <summary>
/// Streaming recognition session backed by a <see cref="OnlineRecognizer"/> and <see cref="OnlineStream"/>,
/// with optional offline punctuation restoration applied when a segment is finalized.
/// </summary>
internal sealed class SherpaOnnxSpeechRecognitionSession(
    SherpaOnnxModelMetadata metadata,
    OnlineRecognizer recognizer,
    OfflinePunctuation? punctuation = null,
    ILogger? logger = null
) : IStreamingSpeechRecognitionSession
{
    private OnlineStream? _stream;
    private string? _lastPartial;
    private string? _lastRawCommitted;
    private int _isCompleted;
    private int _isDisposed;

    public MicrophoneCaptureOptions CaptureOptions { get; } = new(
        SampleRate: metadata.RuntimeOptions.SampleRate,
        Channels: 1,
        PeriodSizeInFrames: 1600);

    public async IAsyncEnumerable<SpeechRecognitionUpdate> RecognizeAsync(
        IAsyncEnumerable<AudioFrame> input,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        ObjectDisposedException.ThrowIf(_isDisposed != 0, this);
        _stream = recognizer.CreateStream();
        yield return new SpeechRecognitionUpdate.Started();

        await foreach (var frame in input.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (Volatile.Read(ref _isCompleted) != 0)
            {
                break;
            }

            if (frame.Samples.IsEmpty) continue;

            var mono = ConvertToMono(frame.Samples.Span, frame.Channels);
            _stream.AcceptWaveform(frame.SampleRate, mono);

            foreach (var update in DecodeAvailable(finalizeEndpoint: true))
            {
                yield return update;
            }
        }

        foreach (var update in FinishStream())
        {
            yield return update;
        }

        yield return new SpeechRecognitionUpdate.Completed();
    }

    public ValueTask CompleteAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Exchange(ref _isCompleted, 1);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) != 0) return ValueTask.CompletedTask;

        _stream?.Dispose();
        _stream = null;
        punctuation?.Dispose();
        recognizer.Dispose();
        return ValueTask.CompletedTask;
    }

    private static float[] ConvertToMono(ReadOnlySpan<float> samples, int channels)
    {
        if (channels <= 1) return samples.ToArray();

        var frameCount = samples.Length / channels;
        var mono = new float[frameCount];
        for (var i = 0; i < frameCount; i++)
        {
            var sum = 0.0f;
            var baseIndex = i * channels;
            for (var c = 0; c < channels; c++)
            {
                sum += samples[baseIndex + c];
            }

            mono[i] = sum / channels;
        }

        return mono;
    }

    private IEnumerable<SpeechRecognitionUpdate> DecodeAvailable(bool finalizeEndpoint)
    {
        if (_stream is null) yield break;

        while (recognizer.IsReady(_stream))
        {
            recognizer.Decode(_stream);
        }

        var result = recognizer.GetResult(_stream).Text.Trim();
        if (!string.Equals(result, _lastPartial, StringComparison.Ordinal))
        {
            _lastPartial = result;
            yield return !string.IsNullOrWhiteSpace(result) ? new SpeechRecognitionUpdate.Partial(result) : new SpeechRecognitionUpdate.Reset();
        }

        if (!finalizeEndpoint || !recognizer.IsEndpoint(_stream)) yield break;

        foreach (var update in FinalizeSegment(result))
        {
            yield return update;
        }

        recognizer.Reset(_stream);
        _lastPartial = null;
    }

    private IEnumerable<SpeechRecognitionUpdate> FinishStream()
    {
        if (_stream is null) yield break;

        _stream.InputFinished();
        while (recognizer.IsReady(_stream))
        {
            recognizer.Decode(_stream);
        }

        var result = recognizer.GetResult(_stream).Text.Trim();
        foreach (var update in FinalizeSegment(result))
        {
            yield return update;
        }
    }

    private IEnumerable<SpeechRecognitionUpdate> FinalizeSegment(string text)
    {
        text = text.Trim();
        if (!string.IsNullOrWhiteSpace(text) && !string.Equals(text, _lastRawCommitted, StringComparison.Ordinal))
        {
            _lastRawCommitted = text;
            var finalized = ApplyPunctuation(text);
            yield return new SpeechRecognitionUpdate.Committed(finalized);
        }

        yield return new SpeechRecognitionUpdate.Reset();
    }

    private string ApplyPunctuation(string text)
    {
        if (punctuation is null) return text;

        try
        {
            var punctuated = punctuation.AddPunct(text).Trim();
            return string.IsNullOrWhiteSpace(punctuated) ? text : punctuated;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Offline punctuation failed; falling back to unpunctuated segment.");
            return text;
        }
    }
}
