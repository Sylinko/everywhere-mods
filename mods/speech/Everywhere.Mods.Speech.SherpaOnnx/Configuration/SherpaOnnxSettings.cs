using System.Text.Json.Serialization;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using Everywhere.Configuration;
using Everywhere.I18N;
using Everywhere.Mods.Speech.SherpaOnnx.Models;
using Everywhere.Mods.Speech.SherpaOnnx.Views;

namespace Everywhere.Mods.Speech.SherpaOnnx.Configuration;

/// <summary>
/// Persisted configuration and nested settings UI items for the Sherpa-ONNX speech engine.
/// </summary>
[GeneratedSettingsItems]
public sealed partial class SherpaOnnxSettings : ObservableObject
{
    [JsonIgnore]
    private SherpaOnnxModelRegistry? _registry;

    [JsonIgnore]
    private SherpaOnnxModelInstaller? _installer;

    [JsonIgnore]
    private ILauncher? _launcher;

    /// <summary>
    /// Gets or sets the identifier of the active Zipformer streaming model.
    /// </summary>
    [SettingsItemIgnore]
    [ObservableProperty]
    public partial string? ModelId { get; set; } = SherpaOnnxModelRegistry.DefaultModelId;

    /// <summary>
    /// Gets or sets a value indicating whether Sherpa-ONNX applies offline punctuation on finalized utterances.
    /// </summary>
    [SettingsItemIgnore]
    [ObservableProperty]
    public partial bool IsPunctuationEnabled { get; set; }

    /// <summary>
    /// Renders the interactive model list and download manager inside the Sherpa-ONNX engine group.
    /// </summary>
    [JsonIgnore]
    [DynamicLocaleKey(
        LocaleKey.SherpaOnnxSettings_Model_Header,
        LocaleKey.SherpaOnnxSettings_Model_Description)]
    [SettingsItem(Group = LocaleKey.SherpaOnnxSettings_Group_Model, Classes = ["FullWidth"], Index = 0)]
    public SettingsControl<SherpaOnnxModelSelector> ModelSelectorControl => new(
        () => new SherpaOnnxModelSelector(this, _registry, _installer, _launcher),
        isCacheEnabled: false);

    /// <summary>
    /// Renders the automatic punctuation toggle and CT-Transformer model manager inside the Sherpa-ONNX engine group.
    /// </summary>
    [JsonIgnore]
    [DynamicLocaleKey(
        LocaleKey.SherpaOnnxSettings_Punctuation_Header,
        LocaleKey.SherpaOnnxSettings_Punctuation_Description)]
    [SettingsItem(Group = LocaleKey.SherpaOnnxSettings_Group_Model, Classes = ["FullWidth"], Index = 1)]
    public SettingsControl<SherpaOnnxPunctuationControl> PunctuationControl => new(
        () => new SherpaOnnxPunctuationControl(this, _registry, _installer),
        isCacheEnabled: false);

    /// <summary>
    /// Gets or sets the number of CPU threads allocated to ONNX Runtime inference (0 selects all cores).
    /// </summary>
    [DynamicLocaleKey(
        LocaleKey.SherpaOnnxSettings_ThreadCount_Header,
        LocaleKey.SherpaOnnxSettings_ThreadCount_Description)]
    [SettingsIntegerItem(Min = 0, Max = 16, IsSliderVisible = true, IsTextBoxVisible = true, Group = LocaleKey.SherpaOnnxSettings_Group_Model, Index = 2)]
    [ObservableProperty]
    public partial int ThreadCount { get; set; } = 2;

    internal void AttachServices(
        SherpaOnnxModelRegistry registry,
        SherpaOnnxModelInstaller installer,
        ILauncher? launcher = null
    )
    {
        _registry = registry;
        _installer = installer;
        _launcher = launcher;
    }

    internal void DetachServices()
    {
        _registry = null;
        _installer = null;
        _launcher = null;
    }
}

[GeneratedSettingsDescriptor(typeof(SherpaOnnxSettings))]
internal sealed partial class SherpaOnnxSettingsDescriptors;

[JsonSourceGenerationOptions(WriteIndented = true, AllowTrailingCommas = true)]
[JsonSerializable(typeof(SherpaOnnxSettings))]
internal sealed partial class SherpaOnnxSettingsJsonSerializerContext : JsonSerializerContext;
