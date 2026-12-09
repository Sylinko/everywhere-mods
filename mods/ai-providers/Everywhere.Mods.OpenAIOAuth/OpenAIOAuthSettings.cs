using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using Everywhere.Authentication;
using Everywhere.Configuration;
using Everywhere.I18N;
using Everywhere.Views;
using ModLocaleKey = Everywhere.Mods.OpenAIOAuth.I18N.LocaleKey;

namespace Everywhere.Mods.OpenAIOAuth;

/// <summary>
/// Exposes account sign-in and management UI for <c>everywhere.openai-oauth</c> inside Mod Settings.
/// Account secrets stay in isolated protected storage rather than settings JSON.
/// </summary>
[GeneratedSettingsItems]
public sealed partial class OpenAIOAuthSettings(
    IAuthenticationProviderRegistry authRegistry,
    Settings hostSettings
) : ObservableObject
{
    [JsonIgnore]
    [DynamicLocaleKey(
        ModLocaleKey.Settings_Accounts_Header,
        ModLocaleKey.Settings_Accounts_Description)]
    [SettingsItem(Group = "_")]
    public SettingsControl<ManageAuthenticationAccountsForm> AccountsControl => new(() =>
        new ManageAuthenticationAccountsForm(authRegistry, hostSettings)
        {
            ProviderId = OpenAIOAuthMod.ModId,
            ShowProviderHeader = false
        });
}
