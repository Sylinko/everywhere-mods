using Avalonia.Platform.Storage;
using Everywhere.Configuration;
using Everywhere.Modding.Abstractions;
using Everywhere.Mods.Speech.Abstractions;
using Everywhere.Mods.Speech.Configuration;
using Microsoft.Extensions.Logging;

namespace Everywhere.Mods.Speech.Windows;

/// <summary>
/// Windows platform entrypoint for <c>everywhere.speech</c> that wires up
/// the native <see cref="WinRTSpeechRecognitionEngine"/>.
/// </summary>
public sealed class WindowsSpeechMod : SpeechMod
{
    /// <inheritdoc />
    protected override ISpeechRecognitionEngine CreateBuiltInEngine(
        IModContext context,
        SpeechSettings settings,
        IKeyValueStorage keyValueStorage,
        ILauncher launcher,
        ILoggerFactory loggerFactory
    ) => new WinRTSpeechRecognitionEngine(
        settings,
        keyValueStorage,
        launcher,
        loggerFactory.CreateLogger<WinRTSpeechRecognitionEngine>());
}
