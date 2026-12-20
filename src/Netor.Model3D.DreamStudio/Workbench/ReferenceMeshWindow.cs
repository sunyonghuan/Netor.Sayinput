using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Netor.Model3D.DreamStudio.Rendering;
using Arc = TKCode.Arc;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;
using static Netor.Model3D.DreamStudio.Workbench.StudioPalette;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class ReferenceMeshWindow : Window
{
    private const int MaxFiles = 8;
    private const string PickHint = "单击模型，查看面和顶点的原始坐标。";
    private readonly string[] _paths;
    private readonly List<Arc.Button> _files = [];
    private readonly Border _viewport = new() { Background = PanelBackground, ClipToBounds = true };
    private readonly TextBlock _title = Label("参考网格", 18, true);
    private readonly TextBlock _status = Label("", 12);
    private readonly TextBlock _renderer = Label("", 12);
    private readonly TextBlock _stats = Plain("");
    private readonly TextBlock _selection = Label(PickHint);
    private readonly Arc.Button _reload;
    private MeshDisplayMode _mode = MeshDisplayMode.Overlay;
    private int _requested;
    private bool _closed;

    public ReferenceMeshWindow(string[] paths)
    {
        _paths = paths.Length is >= 1 and <= MaxFiles ? paths : [];
        Title = "Sayinput · DreamStudio · 本地参考网格";
        Width = 1152;
        Height = 800;
        MinWidth = 820;
        MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = PanelBackground;
        _reload = FlatTool("重载所选 OBJ (Ctrl+R)", Arc.ArcIcons.RefreshCw, Reload);
        _reload.IsEnabled = _paths.Length > 0;
        Content = Columns("*,324", Preview(), Inspector());
        ConnectViewport();
        AddHandler(KeyDownEvent, Hotkey, RoutingStrategies.Tunnel);
        Closed += (_, _) =>
        {
            _closed = true;
            _load?.Cancel();
            EndGesture();
            ReleaseScenes();
        };
        if (_paths.Length > 0) Opened += (_, _) => RequestFile(0);
        else Notice("参数有误。请用 --mesh 后接 1 至 8 个本地 OBJ 文件路径重新启动。", true);
    }

    private Grid Preview()
    {
        _title.TextWrapping = TextWrapping.NoWrap;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        var modes = Choices("显示模式", ["灰模", "线框", "叠加"], 2, index =>
        {
            _mode = index switch { 0 => MeshDisplayMode.Solid, 1 => MeshDisplayMode.Wireframe, _ => MeshDisplayMode.Overlay };
            Scene?.SetDisplayMode(_mode);
        });
        var top = Columns("*,Auto,36", _title, modes, FlatTool("复位视角 (R)", Arc.ArcIcons.RotateCcw, ResetCamera));
        top.Margin = new Thickness(16, 8);
        var help = Label("单击拾取 · 左键旋转 · 右键平移 · 滚轮缩放 · R 复位", 12);
        help.Margin = new Thickness(16, 12);
        return Rows("Auto,*,Auto", top, _viewport, help);
    }

    private Border Inspector()
    {
        var back = FlatAction("切回工作台", OpenStudio);
        ToolTip.SetTip(back, "退出只读预览，按原启动方式打开默认工作区");
        var heading = Columns("*,Auto,36", Label("本地 OBJ", 14, true), back, _reload);
        _renderer.Foreground = Error;
        _renderer.IsVisible = false;
        _status.IsVisible = false;
        var messages = new ScrollViewer { MaxHeight = 96, Content = Stack(_status, _renderer) };
        var header = Stack(heading, Label("仅本地只读 · 按数字键切换文件", 12), messages);
        var list = Stack();
        list.Spacing = 4;
        AutomationProperties.SetName(list, "参考网格文件");
        for (int i = 0; i < _paths.Length; i++)
        {
            int index = i;
            string name = $"{i + 1}    {Path.GetFileName(_paths[i])}";
            var item = ActionButton(name, () => RequestFile(index));
            item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            item.Content = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 };
            ToolTip.SetTip(item, _paths[i]);
            _files.Add(item);
            list.Children.Add(item);
        }
        var info = Stack(_stats, Label("拾取 · 原坐标 (X, Y, Z)", 14, true), _selection);
        info.Margin = new Thickness(0, 12, 12, 0);
        return new Border
        {
            Background = Glass, Padding = new Thickness(16),
            Child = Rows("Auto,*,Auto", header, new ScrollViewer { Content = list },
                new ScrollViewer { Content = info, MaxHeight = 256 })
        };
    }

    private static Grid Rows(string heights, params Control[] controls)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions(heights) };
        for (int i = 0; i < controls.Length; i++)
        {
            Grid.SetRow(controls[i], i);
            grid.Children.Add(controls[i]);
        }
        return grid;
    }

    private void OpenStudio()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        try
        {
            var studio = new StudioWindow();
            studio.Show();
            desktop.MainWindow = studio;
            Close();
        }
        catch (Exception ex)
        {
            ReportError("无法打开工作台", ex);
        }
    }
}
