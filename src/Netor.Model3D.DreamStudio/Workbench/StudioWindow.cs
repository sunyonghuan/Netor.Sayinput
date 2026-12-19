using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Arc = TKCode.Arc;
using Netor.Model3D.DreamStudio.Animation;
using Netor.Model3D.DreamStudio.Editing;
using Netor.Model3D.DreamStudio.Model;
using Netor.Model3D.DreamStudio.Rendering;
using Netor.Model3D.DreamStudio.Storage;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow : Window
{
    private const string AppTitle = "Sayinput · DreamStudio";
    private readonly StudioPackageStore _store = new();
    private readonly ScenePresenter _scene = new();
    private StudioSession _editor;
    private Playback Player => _editor.Player;
    private StudioPackage Pack => _editor.Package;
    private Character Actor => _editor.Actor;
    private readonly Border _panel = new();
    private readonly Arc.Button _open;
    private readonly TextBlock _source = Label(""), _message = Label(""), _clock = Label("");
    private readonly TextBlock _renderer = Label("");
    private readonly Arc.Tabs _tabs = new();
    private readonly Arc.Button _undo, _redo;
    private readonly StackPanel _page = Stack();
    private readonly ScrollViewer _scroll = new();
    private readonly Border _trialBar = new();
    private readonly string[] _titles = ["模型参数", "五官发型", "表情", "上装", "下装", "头饰", "配饰", "鞋袜", "套装", "动画", "场景"];
    private int _tab;
    private string _origin = "内置包";
    private Point? _drag;
    private bool _closing, _modal;
    // 当前会话来源文件的 schemaVersion；旧版（1）文件保存前需确认升级。
    private int _sourceVersion = 2;
    private string[] _sourceDiscarded = [];
    private readonly Border _dirtyDot = new();
    private Character? _trial;

    public StudioWindow()
    {
        Title = AppTitle;
        Width = 1152;
        Height = 800;
        MinWidth = 660;
        MinHeight = 510;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _editor = LoadStartup();
        Background = Brushes.Black;
        _open = FlatTool("展开工作台 (F6)", Arc.ArcIcons.PanelLeft, Fold);
        ToolTip.SetTip(_open, "展开工作台 (F6)");
        _open.IsVisible = false;
        _open.VerticalAlignment = VerticalAlignment.Top;
        _open.HorizontalAlignment = HorizontalAlignment.Right;
        _open.Margin = new Thickness(0, 8, 8, 0);
        _undo = FlatTool("撤销 (Ctrl+Z)", Arc.ArcIcons.Undo2, () => Change(_editor.Undo));
        _redo = FlatTool("重做 (Ctrl+Y)", Arc.ArcIcons.Redo2, () => Change(_editor.Redo));
        CreatePanel();
        // 右侧抽屉容器：面板与拖动条同层，覆盖在视口上方。
        var drawer = new Grid { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Stretch };
        drawer.Children.Add(_panel);
        drawer.Children.Add(_resizer);
        Content = new Grid { Children = { _scene.View, _scene.Coordinates, drawer, _open } };
        ConnectViewport();
        AddHandler(KeyDownEvent, Hotkey, RoutingStrategies.Tunnel);
        Closing += ClosingWindow;
        Closed += (_, _) => _scene.Dispose();
        Refresh();
    }

    private void ConnectViewport()
    {
        var view = _scene.View;
        view.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(view).Properties.IsLeftButtonPressed) return;
            view.Focus();
            _drag = e.GetPosition(view);
            e.Pointer.Capture(view);
            e.Handled = true;
        };
        view.PointerMoved += (_, e) =>
        {
            if (_drag is not { } last) return;
            var next = e.GetPosition(view);
            _scene.Rotate((float)(next.X - last.X), (float)(next.Y - last.Y));
            _drag = next;
        };
        view.PointerReleased += (_, e) => { _drag = null; e.Pointer.Capture(null); };
        view.PointerCaptureLost += (_, _) => _drag = null;
        view.PointerWheelChanged += (_, e) =>
        {
            _scene.Magnify(_scene.Zoom * MathF.Pow(1.11f, (float)e.Delta.Y));
            e.Handled = true;
        };
        view.PropertyChanged += (_, e) =>
        {
            if (e.Property == TKCode.Arc.Viewport3D.RendererErrorProperty)
            {
                _renderer.Text = view.RendererError == null ? "" : "渲染失败：" + view.RendererError;
                _renderer.IsVisible = view.RendererError != null;
            }
        };
        view.FrameRendering += (_, args) =>
        {
            if (!Player.Running || _modal) return;
            Player.Tick(args.Elapsed.TotalMilliseconds);
            _scene.Advance(Player);
            UpdateClock();
            args.RequestNextFrame = Player.Running;
        };
    }

    private void Hotkey(object? sender, KeyEventArgs e)
    {
        if (_modal) return;
        bool editing = e.Source is TextBox || e.Source is Visual visual && visual.FindAncestorOfType<TextBox>() is not null;
        if (e.KeyModifiers == KeyModifiers.Control)
        {
            switch (e.Key)
            {
                case Key.S: SaveCommand(); break;
                case Key.R: ReloadCommand(); break;
                case Key.Z when !editing: Change(_editor.Undo); break;
                case Key.Y when !editing: Change(_editor.Redo); break;
                default: return;
            }
        }
        else if (e.KeyModifiers == KeyModifiers.None)
        {
            switch (e.Key)
            {
                case Key.F6: Fold(); break;
                case Key.F7: Wave(false); break;
                case Key.F8: Wave(true); break;
                case Key.F9: SwapLeft(); break;
                case Key.Escape when _trial is not null && !editing: CancelTrial(); break;
                case Key.Space when !editing && !_panel.IsKeyboardFocusWithin && !_open.IsFocused: TogglePlay(); break;
                default: return;
            }
        }
        else return;
        e.Handled = true;
    }
}
