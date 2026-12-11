using Everywhere.I18N;

namespace Everywhere.Mods.Speech.Abstractions;

/// <summary>
/// Describes metadata and capabilities exposed by a registered speech recognition engine.
/// </summary>
/// <param name="NameKey">Localized display name key for the engine.</param>
/// <param name="DescriptionKey">Optional localized description key for the engine.</param>
/// <param name="Capabilities">Capability flags advertised by the engine.</param>
/// <param name="SupportedLanguages">Supported BCP-47 language tags.</param>
public sealed record SpeechRecognitionEngineDescriptor(
    IDynamicLocaleKey NameKey,
    IDynamicLocaleKey? DescriptionKey,
    SpeechRecognitionCapabilities Capabilities,
    IReadOnlyList<string> SupportedLanguages
);
