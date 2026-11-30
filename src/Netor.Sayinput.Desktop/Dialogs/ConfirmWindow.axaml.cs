using Avalonia.Interactivity;
using Netor.Sayinput.Desktop.Shell;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Dialogs;

public partial class ConfirmWindow : ArcWindow
{
    public ConfirmWindow()
    {
        InitializeComponent();
        AppIcon.Apply(this);
    }

    public ConfirmWindow(string message)
        : this()
    {
        MessageText.Text = message;
    }

    private void Confirm_Click(object? sender, RoutedEventArgs e) => Close(true);

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
