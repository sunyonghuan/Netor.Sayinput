using Netor.Sayinput.Desktop.Shell;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Dialogs;

public partial class FirstRunWindow : ArcWindow
{
    public FirstRunWindow()
    {
        InitializeComponent();
        AppIcon.Apply(this);
        DataContext = new FirstRunGuide(Close);
    }
}
