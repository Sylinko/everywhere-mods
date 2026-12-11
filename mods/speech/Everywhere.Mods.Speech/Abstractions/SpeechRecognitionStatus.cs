namespace Everywhere.Mods.Speech.Abstractions;

/// <summary>
/// Represents the current operational state of the speech recognition service.
/// </summary>
public enum SpeechRecognitionStatus
{
    /// <summary>
    /// No supported speech recognition engine is currently available.
    /// </summary>
    NotAvailable = 0,

    /// <summary>
    /// An engine is ready and idle.
    /// </summary>
    Standby = 1,

    /// <summary>
    /// A speech recognition session is initializing.
    /// </summary>
    Starting = 2,

    /// <summary>
    /// Audio capture or live recognition is actively running.
    /// </summary>
    Recording = 3,

    /// <summary>
    /// Audio capture has stopped and final transcription is completing.
    /// </summary>
    Transcribing = 4
}
