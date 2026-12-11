using System.Text.Json.Serialization;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using Everywhere.Configuration;
using Everywhere.I18N;
using Everywhere.Interop;
using Everywhere.Mods.Speech.Abstractions;
using Everywhere.Mods.Speech.Views;
using Everywhere.Views;

namespace Everywhere.Mods.Speech.Configuration;

/// <summary>
/// Persisted user configuration and generated settings UI items for the base speech mod.
/// </summary>
[GeneratedSettingsItems]
public sealed partial class SpeechSettings : ObservableObject
{
    [JsonIgnore]
    private ILauncher? _launcher;

    /// <summary>
    /// Gets or sets the selected <see cref="ISpeechRecognitionEngine.Id"/>.
    /// </summary>
    [SettingsItemIgnore]
    [ObservableProperty]
    public partial string? SelectedEngineId { get; set; }

    /// <summary>
    /// Gets or sets the preferred microphone device identifier, or <see langword="null"/> for the system default.
    /// </summary>
    [SettingsItemIgnore]
    [ObservableProperty]
    public partial string? MicrophoneDeviceId { get; set; }

    /// <summary>
    /// Gets or sets the preferred BCP-47 language tag for built-in OS speech engines,
    /// or <see langword="null"/> to follow the system language.
    /// </summary>
    [SettingsItemIgnore]
    [ObservableProperty]
    public partial string? NativeEngineLanguage { get; set; }

    /// <summary>
    /// Renders the top-level speech recognition engine selector and live status banner.
    /// </summary>
    [JsonIgnore]
    [DynamicLocaleKey(
        LocaleKey.SpeechSettings_ActiveEngine_Header,
        LocaleKey.SpeechSettings_ActiveEngine_Description)]
    [SettingsItem(Group = LocaleKey.SpeechSettings_Group_Engine, Classes = ["FullWidth"], Index = 0)]
    public SettingsControl<SpeechEngineSelectorControl> EngineSelectorControl => new(
        () => new SpeechEngineSelectorControl(this),
        isCacheEnabled: false);

    /// <summary>
    /// Renders the microphone device selector and live level meter.
    /// </summary>
    [JsonIgnore]
    [DynamicLocaleKey(
        LocaleKey.SpeechSettings_Microphone_Header,
        LocaleKey.SpeechSettings_Microphone_Description)]
    [SettingsItem(Group = LocaleKey.SpeechSettings_Group_AudioAndInput, Index = 1)]
    public SettingsControl<MicrophoneSelectorControl> MicrophoneControl => new(
        () => new MicrophoneSelectorControl(this, SpeechRecognitionRegistry.AudioDevices, _launcher),
        isCacheEnabled: false);

    /// <summary>
    /// Gets or sets how keyboard shortcuts start and stop dictation.
    /// </summary>
    [DynamicLocaleKey(
        LocaleKey.SpeechSettings_ActivationMode_Header,
        LocaleKey.SpeechSettings_ActivationMode_Description)]
    [SettingsItem(Group = LocaleKey.SpeechSettings_Group_AudioAndInput, Index = 2)]
    [ObservableProperty]
    public partial SpeechRecognitionActivationMode ActivationMode { get; set; } = SpeechRecognitionActivationMode.Both;

    /// <summary>
    /// Gets or sets the shortcut used inside the chat input box to start or stop speech recognition.
    /// </summary>
    [SettingsItemIgnore]
    [ObservableProperty]
    public partial KeyboardShortcut ChatShortcut { get; set; } = new(Key.R, KeyModifiers.Control);

    /// <summary>
    /// Renders the chat window shortcut editor control.
    /// </summary>
    [JsonIgnore]
    [DynamicLocaleKey(
        LocaleKey.SpeechSettings_ChatShortcut_Header,
        LocaleKey.SpeechSettings_ChatShortcut_Description)]
    [SettingsItem(Group = LocaleKey.SpeechSettings_Group_AudioAndInput, Index = 3)]
    public SettingsControl<KeyboardShortcutInputBox> ChatShortcutControl => new(
        () => new KeyboardShortcutInputBox
        {
            MinWidth = 220,
            [!KeyboardShortcutInputBox.ShortcutProperty] = CompiledBinding.Create(
                static (SpeechSettings settings) => settings.ChatShortcut,
                source: this,
                mode: BindingMode.TwoWay)
        },
        isCacheEnabled: false);

    /// <summary>
    /// Gets or sets the shortcut used on the text selection toolbar to switch into chat input and start speech recognition.
    /// </summary>
    [SettingsItemIgnore]
    [ObservableProperty]
    public partial KeyboardShortcut ToolbarShortcut { get; set; } = new(Key.R, KeyModifiers.Control);

    /// <summary>
    /// Renders the selection toolbar shortcut editor control.
    /// </summary>
    [JsonIgnore]
    [DynamicLocaleKey(
        LocaleKey.SpeechSettings_ToolbarShortcut_Header,
        LocaleKey.SpeechSettings_ToolbarShortcut_Description)]
    [SettingsItem(Group = LocaleKey.SpeechSettings_Group_AudioAndInput, Index = 4)]
    public SettingsControl<KeyboardShortcutInputBox> ToolbarShortcutControl => new(
        () => new KeyboardShortcutInputBox
        {
            MinWidth = 220,
            [!KeyboardShortcutInputBox.ShortcutProperty] = CompiledBinding.Create(
                static (SpeechSettings settings) => settings.ToolbarShortcut,
                source: this,
                mode: BindingMode.TwoWay)
        },
        isCacheEnabled: false);

    /// <summary>
    /// Gets or sets whether completed dictation automatically submits the chat message.
    /// </summary>
    [DynamicLocaleKey(
        LocaleKey.SpeechSettings_ShouldAutoSend_Header,
        LocaleKey.SpeechSettings_ShouldAutoSend_Description)]
    [SettingsItem(Group = LocaleKey.SpeechSettings_Group_AudioAndInput, Index = 5)]
    [ObservableProperty]
    public partial bool ShouldAutoSend { get; set; }

    internal void AttachLauncher(ILauncher? launcher) => _launcher = launcher;

    internal void DetachLauncher() => _launcher = null;
}

/// <summary>
/// Settings card exposed under Settings -> Mods -> Speech Recognition with a link to the full category page.
/// </summary>
[GeneratedSettingsItems]
internal sealed partial class SpeechModSettingsCard(Action openCategoryAction)
{
    [DynamicLocaleKey(
        LocaleKey.SpeechSettings_ModSettingsLink_Header,
        LocaleKey.SpeechSettings_ModSettingsLink_Description)]
    [SettingsItem(Group = "_")]
    public SettingsControl<ModSettingsLinkControl> OpenSettingsControl => new(
        () => new ModSettingsLinkControl(openCategoryAction),
        isCacheEnabled: false);
}

[GeneratedSettingsDescriptor(typeof(SpeechSettings))]
internal sealed partial class SpeechSettingsDescriptors;

[JsonSourceGenerationOptions(WriteIndented = true, AllowTrailingCommas = true)]
[JsonSerializable(typeof(SpeechSettings))]
internal sealed partial class SpeechSettingsJsonSerializerContext : JsonSerializerContext;
