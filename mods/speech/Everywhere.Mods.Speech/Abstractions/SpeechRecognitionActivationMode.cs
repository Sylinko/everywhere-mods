namespace Everywhere.Mods.Speech.Abstractions;

/// <summary>
/// Specifies how users can activate voice input via the keyboard shortcut.
/// </summary>
public enum SpeechRecognitionActivationMode
{
    /// <summary>
    /// Pressing the shortcut toggles recording on and off.
    /// </summary>
    Toggle = 0,

    /// <summary>
    /// Holding the shortcut records until the key is released.
    /// </summary>
    Hold = 1,

    /// <summary>
    /// Supports both quick tap to toggle and holding to talk.
    /// </summary>
    Both = 2
}
