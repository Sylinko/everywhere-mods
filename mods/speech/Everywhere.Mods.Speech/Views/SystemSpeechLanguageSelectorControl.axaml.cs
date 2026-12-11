using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Everywhere.Extensions;
using Everywhere.I18N;
using Everywhere.Mods.Speech.Configuration;
using Everywhere.Mods.Speech.I18N;

namespace Everywhere.Mods.Speech.Views;

/// <summary>
/// Settings control for choosing a recognition language from system-supported speech packs.
/// </summary>
public partial class SystemSpeechLanguageSelectorControl : UserControl
{
    private readonly SpeechSettings _settings;
    private readonly IReadOnlyList<string> _supportedLanguages;
    private readonly ILauncher? _launcher;
    private readonly Uri? _systemSettingsUri;
    private bool _isUpdatingSelection;

    public SystemSpeechLanguageSelectorControl() : this(new SpeechSettings(), [], null, null)
    {
    }

    internal SystemSpeechLanguageSelectorControl(
        SpeechSettings settings,
        IReadOnlyList<string> supportedLanguages,
        ILauncher? launcher,
        Uri? systemSettingsUri
    )
    {
        _settings = settings;
        _supportedLanguages = supportedLanguages;
        _launcher = launcher;
        _systemSettingsUri = systemSettingsUri;
        InitializeComponent();
        LoadOptions();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        LoadOptions();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        LanguageComboBox.ItemsSource = null;
        DataContext = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void LoadOptions()
    {
        _isUpdatingSelection = true;
        try
        {
            var options = new List<SpeechLanguageOption>(_supportedLanguages.Count + 1)
            {
                new(null, new DynamicLocaleKey(LocaleKey.NativeSpeechSettings_Language_FollowSystem))
            };

            foreach (var tag in _supportedLanguages)
            {
                if (string.IsNullOrWhiteSpace(tag)) continue;

                options.Add(new SpeechLanguageOption(tag, new DirectLocaleKey(FormatLanguageDisplayName(tag))));
            }

            LanguageComboBox.ItemsSource = options;
            LanguageComboBox.SelectedItem = options.FirstOrDefault(
                option => string.Equals(option.LanguageTag, _settings.NativeEngineLanguage, StringComparison.OrdinalIgnoreCase))
                ?? options[0];

            OpenSystemSettingsButton.IsVisible = _launcher is not null && _systemSettingsUri is not null;
        }
        finally
        {
            _isUpdatingSelection = false;
        }
    }

    private void HandleSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingSelection || LanguageComboBox.SelectedItem is not SpeechLanguageOption option) return;

        _settings.NativeEngineLanguage = option.LanguageTag;
    }

    private void HandleOpenSystemSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (_launcher is null || _systemSettingsUri is null) return;

        _launcher.LaunchUriAsync(_systemSettingsUri).Detach();
    }

    private static string FormatLanguageDisplayName(string tag)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(tag);
            return $"{culture.NativeName} ({tag})";
        }
        catch (CultureNotFoundException)
        {
            return tag;
        }
    }
}

internal sealed record SpeechLanguageOption(string? LanguageTag, IDynamicLocaleKey DisplayNameKey);
