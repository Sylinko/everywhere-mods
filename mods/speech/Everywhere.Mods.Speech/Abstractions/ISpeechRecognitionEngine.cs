using Everywhere.Collections;
using Everywhere.Common.Notification;
using Everywhere.Configuration;

namespace Everywhere.Mods.Speech.Abstractions;

/// <summary>
/// Defines a speech recognition engine provider that can be registered with <see cref="SpeechRecognitionRegistry"/>.
/// </summary>
public interface ISpeechRecognitionEngine
{
    /// <summary>
    /// Gets the unique stable engine identifier (for example <c>winrt</c> or <c>sherpa-onnx</c>).
    /// </summary>
    string Id { get; }

    /// <summary>
    /// Gets descriptive metadata and capability flags for this engine.
    /// </summary>
    SpeechRecognitionEngineDescriptor Descriptor { get; }

    /// <summary>
    /// Gets whether this engine is supported on the current runtime and OS.
    /// </summary>
    bool IsSupported { get; }

    /// <summary>
    /// Gets status or diagnostic notifications displayed in this engine's settings panel.
    /// </summary>
    IReadOnlyBindableList<DynamicNotification> Notifications { get; }

    /// <summary>
    /// Performs lightweight initialization or capability probing.
    /// </summary>
    Task InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a new speech recognition session for <paramref name="request"/>.
    /// </summary>
    Task<ISpeechRecognitionSession> CreateSessionAsync(
        SpeechRecognitionRequest request,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Creates engine-specific settings items rendered inside the nested settings container.
    /// Return a fresh <see cref="SettingsItems"/> or model-backed items; callers detach bindings on unload.
    /// </summary>
    SettingsItems? CreateSettingsItems() => null;
}
