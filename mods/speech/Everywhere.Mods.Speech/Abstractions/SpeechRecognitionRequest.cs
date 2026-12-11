namespace Everywhere.Mods.Speech.Abstractions;

/// <summary>
/// Provides per-session recognition language overrides.
/// </summary>
/// <param name="Language">
/// Optional BCP-47 language tag (for example <c>en-US</c> or <c>zh-CN</c>),
/// or <see langword="null"/> for engine / system default.
/// </param>
public sealed record SpeechRecognitionRequest(
    string? Language = null
);
