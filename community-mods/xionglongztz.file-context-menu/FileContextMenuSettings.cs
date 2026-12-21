using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using Everywhere.Configuration;

namespace xionglongztz.FileContextMenu;

/// <summary>
/// Mod-owned persisted settings stored in <c>DataDirectory/settings.json</c>.
/// The interactive switch itself lives in Everywhere's Settings → General page.
/// </summary>
public sealed partial class FileContextMenuSettings : ObservableObject
{
    /// <summary>
    /// Gets or sets whether the “Ask Everywhere” file context menu entry should be registered.
    /// Defaults to <see langword="true"/>.
    /// </summary>
    [ObservableProperty]
    public partial bool IsFileContextMenuEnabled { get; set; } = true;
}

/// <summary>
/// Provides explicit settings metadata owned by this mod activation.
/// </summary>
[GeneratedSettingsDescriptor(typeof(FileContextMenuSettings))]
public partial class FileContextMenuSettingsDescriptors;

/// <summary>
/// Keeps JSON metadata out of the host's global serializer configuration.
/// </summary>
[JsonSerializable(typeof(FileContextMenuSettings))]
internal partial class FileContextMenuSettingsJsonSerializerContext : JsonSerializerContext;