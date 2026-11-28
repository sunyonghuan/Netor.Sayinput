using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Dialogs;

public partial class FirstRunWindow : ArcWindow
{
    public FirstRunWindow()
    {
        InitializeComponent();
        DataContext = new FirstRunGuide(Close);
    }
}
