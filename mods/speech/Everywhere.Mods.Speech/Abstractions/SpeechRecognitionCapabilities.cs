namespace Everywhere.Mods.Speech.Abstractions;

/// <summary>
/// Describes optional capabilities supported by a speech recognition engine.
/// </summary>
[Flags]
public enum SpeechRecognitionCapabilities
{
    /// <summary>
    /// No optional capabilities are declared.
    /// </summary>
    None = 0,

    /// <summary>
    /// Recognition runs locally without requiring internet connectivity.
    /// </summary>
    Offline = 1 << 0,

    /// <summary>
    /// Recognition is provided by a built-in operating system engine.
    /// </summary>
    SystemNative = 1 << 1,

    /// <summary>
    /// Sessions accept streaming audio frames and emit incremental updates while recording.
    /// </summary>
    Streaming = 1 << 2,

    /// <summary>
    /// Sessions process a complete recorded utterance after capture stops.
    /// </summary>
    Batch = 1 << 3,

    /// <summary>
    /// Sessions support automatic spoken-language detection when no language is specified.
    /// </summary>
    AutoLanguageDetection = 1 << 4,

    /// <summary>
    /// Sessions can use an optional prompt or hotword hint.
    /// </summary>
    PromptHint = 1 << 5,

    /// <summary>
    /// Sessions consume audio captured by the shared microphone pipeline rather than OS capture.
    /// </summary>
    ExternalAudioCapture = 1 << 6
}
