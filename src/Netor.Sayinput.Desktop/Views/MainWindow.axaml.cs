using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.ViewModels;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Views;

public partial class MainWindow : ArcWindow
{
    public MainWindow()
    {
        InitializeComponent();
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
        if (DataContext is ShellViewModel viewModel && sender is Avalonia.Controls.Control control && control.Tag is string text && int.TryParse(text, out var index))
        {
            viewModel.NavIndex = index;
        }
    }
    private async void BrowseHotword_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellViewModel viewModel)
        {
            return;
        }

        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            Title = "选择术语表",
        });
        if (files.Count == 0)
        {
            return;
        }

        var local = files[0].TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(local))
        {
            viewModel.Settings.Draft.StaticFile = local;
        }
    }
}
