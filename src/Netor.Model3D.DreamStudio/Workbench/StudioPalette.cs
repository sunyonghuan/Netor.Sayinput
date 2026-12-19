using Avalonia;
using Avalonia.Media;

namespace Netor.Model3D.DreamStudio.Workbench;

internal static class StudioPalette
{
    public static readonly Color Accent = Color.Parse("#14B8A6");
    public static readonly IBrush Ink = Brush.Parse("#F4F8FB");
    public static readonly IBrush Teal = Brush.Parse("#7CE7D4");
    public static readonly IBrush Muted = Brush.Parse("#BECBD6");
    public static readonly IBrush Error = Brush.Parse("#FF9DAD");
    public static readonly IBrush Edge = Brush.Parse("#4083DEC0");
    public static readonly IBrush Highlight = Brush.Parse("#20FFFFFF");
    public static readonly IBrush Selected = Brush.Parse("#352CD2B8");
    public static readonly IBrush Swatch = Brush.Parse("#FF384852");
    // 面板主体色与窗口/按钮底色一致。
    public static readonly IBrush PanelBackground = Brushes.Black;
    public static readonly IBrush Glass = new LinearGradientBrush
    {
        StartPoint = RelativePoint.TopLeft,
        EndPoint = RelativePoint.BottomRight,
        GradientStops =
        {
            new GradientStop(Color.Parse("#BD263842"), 0),
            new GradientStop(Color.Parse("#B51B222D"), .5),
            new GradientStop(Color.Parse("#AD17232F"), 1)
        }
    };
}
