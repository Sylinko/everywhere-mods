using Everywhere.I18N;

namespace Everywhere.Mods.Speech.Abstractions;

/// <summary>
/// Thrown by a speech recognition engine when prerequisites (such as downloaded models,
/// API credentials, or OS privacy permissions) must be configured before a session can start.
/// </summary>
public sealed class SpeechEngineNotReadyException : Exception
{
    /// <summary>
    /// Gets the identifier of the engine that is not ready.
    /// </summary>
    public string EngineId { get; }

    /// <summary>
    /// Gets the localized dialog title key.
    /// </summary>
    public IDynamicLocaleKey TitleKey { get; }

    /// <summary>
    /// Gets the localized dialog message key explaining the missing prerequisite.
    /// </summary>
    public IDynamicLocaleKey MessageKey { get; }

    /// <summary>
    /// Gets the optional localized action button key (for example, opening engine settings).
    /// </summary>
    public IDynamicLocaleKey? ActionLabelKey { get; }

    /// <summary>
    /// Gets whether confirming the action should open the engine's settings section.
    /// </summary>
    public bool ShouldOpenSettings { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="SpeechEngineNotReadyException"/> class.
    /// </summary>
    public SpeechEngineNotReadyException(
        string engineId,
        IDynamicLocaleKey titleKey,
        IDynamicLocaleKey messageKey,
        IDynamicLocaleKey? actionLabelKey = null,
        bool shouldOpenSettings = true,
        Exception? innerException = null
    ) : base(messageKey.ToString(), innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(engineId);
        ArgumentNullException.ThrowIfNull(titleKey);
        ArgumentNullException.ThrowIfNull(messageKey);

        EngineId = engineId;
        TitleKey = titleKey;
        MessageKey = messageKey;
        ActionLabelKey = actionLabelKey;
        ShouldOpenSettings = shouldOpenSettings;
    }
}
