using Microsoft.Extensions.Logging;

namespace Everywhere.Mods.Speech.Abstractions;

/// <summary>
/// Represents an incremental or lifecycle update emitted during a speech recognition session.
/// </summary>
public abstract record SpeechRecognitionUpdate
{
    private SpeechRecognitionUpdate() { }

    /// <summary>
    /// Indicates that live recognition or capture has started.
    /// </summary>
    public sealed record Started : SpeechRecognitionUpdate;

    /// <summary>
    /// Carries uncommitted hypothesis text for inline preview.
    /// </summary>
    public sealed record Partial(string Text) : SpeechRecognitionUpdate;

    /// <summary>
    /// Carries finalized text that should be committed to the input target.
    /// </summary>
    public sealed record Committed(string Text) : SpeechRecognitionUpdate;

    /// <summary>
    /// Indicates that audio input ended and final recognition processing is underway.
    /// </summary>
    public sealed record Processing : SpeechRecognitionUpdate;

    /// <summary>
    /// Clears uncommitted partial preview state.
    /// </summary>
    public sealed record Reset : SpeechRecognitionUpdate;

    /// <summary>
    /// Signals normal completion of the recognition stream.
    /// </summary>
    public sealed record Completed : SpeechRecognitionUpdate;

    /// <summary>
    /// Carries diagnostic log information emitted by the engine session.
    /// </summary>
    public sealed record Diagnostic(string Message, LogLevel Level = LogLevel.Information) : SpeechRecognitionUpdate;
}
