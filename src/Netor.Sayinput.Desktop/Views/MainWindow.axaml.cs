using Avalonia.Controls;
using Avalonia.Interactivity;
using Netor.Sayinput.Desktop.Controls;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.ViewModels;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Views;

public partial class MainWindow : ArcWindow
{
    public MainWindow()
    {
        InitializeComponent();
        AppIcon.Apply(this);
    }

    private void Theme_Requested(object? sender, ThemeSwitcherChangeRequestedEventArgs e)
    {
        ThemeAppearance.Apply(e.Next == ThemeSwitcherAppearance.Dark);
        if (DataContext is ShellViewModel viewModel)
        {
            viewModel.NoteTheme(e.Next == ThemeSwitcherAppearance.Dark);
        }

        e.Handled = true;
    }

    private void Nav_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel viewModel && sender is Control control && control.Tag is string text && int.TryParse(text, out var index))
        {
            viewModel.NavIndex = index;
            MarkNav(index);
        }
    }

    private void MarkNav(int index)
    {
        ChoiceChip[] chips = [Nav0, Nav1, Nav2, Nav3, Nav4, Nav5, Nav6, Nav7, Nav8, Nav9, Nav10, Nav11];
        for (var i = 0; i < chips.Length; i++)
        {
            chips[i].IsChosen = i == index;
        }
    }
}
