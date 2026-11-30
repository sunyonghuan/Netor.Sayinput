using Avalonia.Interactivity;
using Avalonia.Threading;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Models;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Dialogs;

public partial class RuntimeNoticeWindow : ArcWindow

{
    public RuntimeNoticeWindow()
    {
        InitializeComponent();
        AppIcon.Apply(this);
    }

    public RuntimeNoticeWindow(IReadOnlyList<MissingAsset> missing)
        : this()
    {
        List.ItemsSource = missing;
    }

    public static void Show(IReadOnlyList<MissingAsset> missing)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Show(missing));
            return;
        }

        var dialog = new RuntimeNoticeWindow(missing);
        dialog.Show();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
