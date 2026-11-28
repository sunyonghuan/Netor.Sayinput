using Avalonia.Interactivity;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Dialogs;

public partial class FirstRunWindow : ArcWindow
{
    public FirstRunWindow()
    {
        InitializeComponent();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
