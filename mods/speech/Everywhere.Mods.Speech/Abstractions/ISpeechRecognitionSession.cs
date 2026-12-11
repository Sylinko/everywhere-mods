using Everywhere.Mods.Speech.Abstractions.Audio;

namespace Everywhere.Mods.Speech.Abstractions;

/// <summary>
/// Represents an active speech recognition session.
/// </summary>
public interface ISpeechRecognitionSession : IAsyncDisposable
{
    /// <summary>
    /// Signals that user speech input has ended and requests finalization.
    /// </summary>
    ValueTask CompleteAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Represents a session where the operating system manages microphone capture internally.
/// </summary>
public interface ISystemHostedSpeechRecognitionSession : ISpeechRecognitionSession
{
    /// <summary>
    /// Runs recognition and yields incremental updates until completion.
    /// </summary>
    IAsyncEnumerable<SpeechRecognitionUpdate> RecognizeAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Represents a streaming session consuming live <see cref="AudioFrame"/> chunks.
/// </summary>
public interface IStreamingSpeechRecognitionSession : ISpeechRecognitionSession
{
    /// <summary>
    /// Gets the requested capture format for this session.
    /// </summary>
    MicrophoneCaptureOptions CaptureOptions { get; }

    /// <summary>
    /// Consumes audio frames from <paramref name="input"/> and yields recognition updates.
    /// </summary>
    IAsyncEnumerable<SpeechRecognitionUpdate> RecognizeAsync(
        IAsyncEnumerable<AudioFrame> input,
        CancellationToken cancellationToken = default
    );
}

/// <summary>
/// Represents a batch session that transcribes a complete recorded audio buffer.
/// </summary>
public interface IBatchSpeechRecognitionSession : ISpeechRecognitionSession
{
    /// <summary>
    /// Gets the requested capture format for this session.
    /// </summary>
    MicrophoneCaptureOptions CaptureOptions { get; }

    /// <summary>
    /// Transcribes the recorded float32 PCM samples after capture completes.
    /// </summary>
    Task<string> TranscribeAsync(
        ReadOnlyMemory<float> samples,
        int sampleRate,
        SpeechRecognitionRequest request,
        CancellationToken cancellationToken = default
    );
}
