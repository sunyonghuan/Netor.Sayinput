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
    private readonly ScenePresenter _scene = new();
    private readonly StudioPackageStore? _store;
    private StudioSession? _editor;
    private StudioPackageStore Store => _store ?? throw new InvalidOperationException("只读预览没有工作包");
    private StudioSession Editor => _editor ?? throw new InvalidOperationException("只读预览没有编辑会话");
    private Playback Player => Editor.Player;
    private StudioPackage Pack => Editor.Package;
    private Character Actor => Editor.Actor;
    private readonly Border _panel = new();
    private readonly Arc.Button _open;
    private readonly TextBlock _workspace = Label("", 12, true);
    private readonly TextBlock _source = Label(""), _message = Label(""), _clock = Label("");
    private readonly TextBlock _renderer = Label("");
    private readonly Arc.Tabs _tabs = new();
    private Arc.Button? _undo, _redo;
    private readonly StackPanel _page = Stack();
    private readonly ScrollViewer _scroll = new();
    private readonly Border _trialBar = new();
    private readonly string[] _titles = ["模型", "五官", "表情", "发型", "上装", "下装", "头饰", "配饰", "鞋袜", "套装", "动画", "场景"];
    private int _tab;
    private string _origin = "内置包";
    private Point? _drag;
    private bool _closing, _modal;
    // 当前会话来源文件的 schemaVersion；旧版（v1/v2）文件保存前需确认升级。
    private int _sourceVersion = PackageCodec.CurrentSchemaVersion;
    private string[] _sourceDiscarded = [];
    private readonly Border _dirtyDot = new();
    private Character? _trial;

    public StudioWindow(string? initialFolder = null) : this(initialFolder, referencePath: null) { }

    private StudioWindow(string? initialFolder, string? referencePath, bool shapeMesh = false)
    {
        _referencePath = referencePath;
        IsShapeMesh = IsReference && shapeMesh;
        Title = AppTitle;
        Width = 1152;
        Height = 800;
        MinWidth = 660;
        MinHeight = 510;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowDecorations = WindowDecorations.None;
        ExtendClientAreaToDecorationsHint = true;
        Background = Brushes.Transparent;
        if (IsReference)
        {
            if (IsShapeMesh)
                _editor = new StudioSession(new StudioPackage(PackageRules.CurrentSchemaVersion,
                    PackageRules.CurrentRig, new Character("mesh", "参考模型", []), [], [], []));
            else
                _titles = ["场景"];
            InitializeReference();
        }
        else
        {
            _store = new StudioPackageStore(initialFolder);
            _editor = LoadStartup(!string.IsNullOrWhiteSpace(initialFolder));
        }
        _open = FlatTool("展开工作台 (F6)", Arc.ArcIcons.PanelLeft, Fold);
        ToolTip.SetTip(_open, "展开工作台 (F6)");
        _open.IsVisible = false;
        _open.VerticalAlignment = VerticalAlignment.Top;
        _open.HorizontalAlignment = HorizontalAlignment.Right;
        _open.Margin = new Thickness(0, 6, 132, 0);
        CreatePanel();
        // 面板与视口并排：面板不遮挡人物，人物始终在可视区域居中。
        // 收起时面板滑出并让出宽度，视口重新占满。
        var side = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(_panel, 1);
        Grid.SetColumn(_resizer, 1);
        side.Children.Add(_panel);
        side.Children.Add(_resizer);
        var chrome = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 0,
            Background = Brushes.Black,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top
        };
        chrome.Children.Add(WindowButton("最小化", Arc.ArcIcons.Minus, () => WindowState = WindowState.Minimized));
        chrome.Children.Add(WindowButton("最大化", Arc.ArcIcons.Square, ToggleWindow));
        chrome.Children.Add(WindowButton("关闭", Arc.ArcIcons.X, Close));
        // 只占标题栏空白，不盖住系统按钮、文件夹和工作区名称。
        // 面板工具栏在标题栏下方，不在这一层之下。
        var drag = new Border
        {
            Height = 32,
            Margin = new Thickness(220, 0, 132, 0),
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top
        };
        drag.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(drag).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };
        drag.DoubleTapped += (_, _) => ToggleWindow();
        var workspace = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 2, 0, 0)
        };
        if (!IsReference)
            workspace.Children.Add(FlatTool("打开文件夹 (Ctrl+O)", Arc.ArcIcons.FolderOpen, OpenFolderCommand));
        _workspace.VerticalAlignment = VerticalAlignment.Center;
        _workspace.Margin = new Thickness(4, 0, 0, 0);
        workspace.Children.Add(_workspace);
        // 交互控件放在拖动层之后，避免标题栏空白抢走点击。
        var shell = new Grid { Children = { _scene.View, _scene.Coordinates, drag, side, workspace, _open, chrome } };
        var frame = new Border
        {
            Background = Brushes.Black,
            CornerRadius = new CornerRadius(0),
            ClipToBounds = false,
            Margin = new Thickness(28),
            BoxShadow = WindowShadow(),
            Child = shell
        };
        Content = frame;
        AddResizeEdges(shell);
        ConnectViewport();
        Closed += (_, _) =>
        {
            _closing = true;
            _shapeLifetime.Cancel();
            _shapeLifetime.Dispose();
            _scene.Dispose();
        };
        if (IsReference)
        {
            AddHandler(KeyDownEvent, ReferenceHotkey, RoutingStrategies.Tunnel);
            DrawPage();
        }
        else
        {
            AddHandler(KeyDownEvent, Hotkey, RoutingStrategies.Tunnel);
            Closing += ClosingWindow;
            Refresh();
        }
    }

    private Arc.Button WindowButton(string name, Avalonia.Media.Geometry icon, Action action)
    {
        var button = FlatTool(name, icon, action);
        button.Width = 42;
        button.Height = 32;
        button.CornerRadius = new CornerRadius(0);
        button.Background = Brushes.Black;
        button.BorderBrush = Brushes.Black;
        button.BorderThickness = default;
        return button;
    }


    private static BoxShadows WindowShadow() => new(new BoxShadow
    {
        OffsetX = 0,
        OffsetY = 0,
        Blur = 32,
        Spread = 4,
        Color = Color.FromArgb(210, 0, 0, 0)
    });

    private void AddResizeEdges(Grid shell)
    {
        const double edge = 6;
        (WindowEdge dir, HorizontalAlignment h, VerticalAlignment v, double? w, double? hgt, Thickness margin)[] grips =
        [
            (WindowEdge.NorthWest, HorizontalAlignment.Left, VerticalAlignment.Top, edge, edge, default),
            (WindowEdge.North, HorizontalAlignment.Stretch, VerticalAlignment.Top, null, edge, new Thickness(edge, 0)),
            (WindowEdge.NorthEast, HorizontalAlignment.Right, VerticalAlignment.Top, edge, edge, default),
            (WindowEdge.West, HorizontalAlignment.Left, VerticalAlignment.Stretch, edge, null, new Thickness(0, edge)),
            (WindowEdge.East, HorizontalAlignment.Right, VerticalAlignment.Stretch, edge, null, new Thickness(0, edge)),
            (WindowEdge.SouthWest, HorizontalAlignment.Left, VerticalAlignment.Bottom, edge, edge, default),
            (WindowEdge.South, HorizontalAlignment.Stretch, VerticalAlignment.Bottom, null, edge, new Thickness(edge, 0)),
            (WindowEdge.SouthEast, HorizontalAlignment.Right, VerticalAlignment.Bottom, edge, edge, default)
        ];
        foreach (var grip in grips)
        {
            var hit = new Border
            {
                Background = Brushes.Transparent,
                HorizontalAlignment = grip.h,
                VerticalAlignment = grip.v,
                Margin = grip.margin,
                Cursor = new Cursor(EdgeCursor(grip.dir)),
                ZIndex = 20
            };
            if (grip.w is { } width) hit.Width = width;
            if (grip.hgt is { } height) hit.Height = height;
            var direction = grip.dir;
            hit.PointerPressed += (_, e) =>
            {
                if (WindowState == WindowState.Maximized || !e.GetCurrentPoint(hit).Properties.IsLeftButtonPressed) return;
                BeginResizeDrag(direction, e);
                e.Handled = true;
            };
            shell.Children.Add(hit);
        }
    }

    private static StandardCursorType EdgeCursor(WindowEdge edge) => edge switch
    {
        WindowEdge.North or WindowEdge.South => StandardCursorType.SizeNorthSouth,
        WindowEdge.West or WindowEdge.East => StandardCursorType.SizeWestEast,
        WindowEdge.NorthWest or WindowEdge.SouthEast => StandardCursorType.TopLeftCorner,
        _ => StandardCursorType.TopRightCorner
    };

    private void ToggleWindow()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        if (Content is Border frame)
        {
            bool max = WindowState == WindowState.Maximized;
            frame.CornerRadius = new CornerRadius(0);
            frame.Margin = new Thickness(max ? 0 : 28);
            frame.BoxShadow = max ? default : WindowShadow();
        }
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
        if (IsReference) return;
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
        if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.O)
        {
            OpenMeshCommand();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers == KeyModifiers.Control)
        {
            switch (e.Key)
            {
                case Key.O: OpenFolderCommand(); break;
                case Key.S: SaveCommand(); break;
                case Key.R: ReloadCommand(); break;
                case Key.Z when !editing: Change(Editor.Undo); break;
                case Key.Y when !editing: Change(Editor.Redo); break;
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
