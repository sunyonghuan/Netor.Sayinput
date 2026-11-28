using Avalonia.Controls;
using Avalonia.Input;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.ViewModels;

namespace Netor.Sayinput.Desktop.Views;

public partial class PanelWindow : Window
{
    public PanelWindow()
    {
        InitializeComponent();
        Opened += (_, _) => WindowChrome.ApplyFloating(this);
        DoubleTapped += (_, _) =>
        {
            if (DataContext is ShellViewModel viewModel)
            {
                viewModel.BeginEditCommand.Execute(null);
            }
        };
        KeyDown += OnKeyDown;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not ShellViewModel viewModel || !viewModel.IsEditing)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            viewModel.CancelEditCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            viewModel.CommitEditCommand.Execute(null);
            e.Handled = true;
        }
    }
}
