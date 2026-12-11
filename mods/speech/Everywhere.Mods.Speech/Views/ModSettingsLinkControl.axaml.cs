using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Everywhere.Mods.Speech.Views;

/// <summary>
/// Navigates from Settings -> Mods -> Speech Recognition to the dedicated Speech Recognition settings category.
/// </summary>
public partial class ModSettingsLinkControl : UserControl
{
    private readonly Action _openCategoryAction;

    public ModSettingsLinkControl() : this(() => { })
    {
    }

    public ModSettingsLinkControl(Action openCategoryAction)
    {
        _openCategoryAction = openCategoryAction;
        InitializeComponent();
    }

    private void HandleOpenSettingsClick(object? sender, RoutedEventArgs e) => _openCategoryAction();
}
