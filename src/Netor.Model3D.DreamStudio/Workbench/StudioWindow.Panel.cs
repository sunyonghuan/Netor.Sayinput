using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Layout;
using Avalonia.Media;
using Arc = TKCode.Arc;
using Netor.Model3D.DreamStudio.Storage;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;
using static Netor.Model3D.DreamStudio.Workbench.StudioPalette;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private const double PanelWidth = 348, PanelMinWidth = 280, PanelMaxWidth = 560;
    private const int PanelDurationMs = 220;
    private readonly TextBlock _trialName = Label("", 12, true);
    private readonly Border _resizer = new();
    private bool _panelOpen = true, _panelAnimating;
    private Control _navigation = new Grid();

    // 当前面板逻辑宽度（不含动画位移）。
    private double _panelWidth = PanelWidth;

    private void CreatePanel()
    {
        // 不透明控制面板：贴右边缘、上下顶满客户区、无圆角；与视口并排，不遮挡人物。
        _panel.HorizontalAlignment = HorizontalAlignment.Stretch;
        _panel.VerticalAlignment = VerticalAlignment.Stretch;
        _panel.Margin = default;
        _panel.Width = _panelWidth;
        _panel.Background = PanelBackground;
        // 玻璃空白也参与命中，面板手势不进入视口。
        _panel.AddHandler(PointerWheelChangedEvent, (_, e) => e.Handled = true,
            Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        _panel.BorderBrush = Edge;
        _panel.BorderThickness = new Thickness(1, 0, 0, 0);
        _panel.CornerRadius = new CornerRadius(0);
        _panel.ClipToBounds = true;
        _scene.ReservePanel(_panelWidth);
        var header = Header();
        var footer = Footer();
        _scroll.Content = _page;
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _page.Margin = new Thickness(12, 4, 12, 8);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 6 };
        Grid.SetRow(_scroll, 1);
        Grid.SetRow(footer, 2);
        // 内容区：左侧竖向导航（固定宽）+ 右侧页面。
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("56,*") };
        body.Children.Add(_navigation);
        Grid.SetColumn(_scroll, 1);
        body.Children.Add(_scroll);
        layout.Children.Add(header);
        layout.Children.Add(body);
        Grid.SetRow(body, 1);
        layout.Children.Add(footer);
        _panel.Child = new Border
        {
            BorderBrush = Highlight, BorderThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(0), Padding = new Thickness(0), Child = layout
        };

        // 左边缘拖动条：调整面板宽度。
        _resizer.Width = 6;
        _resizer.HorizontalAlignment = HorizontalAlignment.Left;
        _resizer.VerticalAlignment = VerticalAlignment.Stretch;
        _resizer.Cursor = new Cursor(StandardCursorType.SizeWestEast);
        _resizer.Background = Brushes.Transparent;
        double? dragStartWidth = null;
        Point? dragOrigin = null;
        _resizer.PointerPressed += (_, e) =>
        {
            dragStartWidth = _panelWidth;
            dragOrigin = e.GetPosition(this);
            e.Pointer.Capture(_resizer);
            e.Handled = true;
        };
        _resizer.PointerMoved += (_, e) =>
        {
            if (dragStartWidth is not { } w0 || dragOrigin is not { } o) return;
            double delta = o.X - e.GetPosition(this).X;
            double limit = Math.Min(PanelMaxWidth, Math.Max(PanelMinWidth, Bounds.Width * .7));
            _panelWidth = Math.Clamp(w0 + delta, PanelMinWidth, limit);
            _panel.Width = _panelWidth;
            FitSliders();
            e.Handled = true;
        };
        _resizer.PointerReleased += (_, e) =>
        {
            dragStartWidth = null;
            dragOrigin = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        _resizer.DetachedFromVisualTree += (_, _) => { dragStartWidth = null; dragOrigin = null; };
    }

    private StackPanel Header()
    {
        // 顶部工作区条：显示当前工作区文件夹名，右侧提供“打开文件夹 (Ctrl+O)”入口。
        _workspace.Foreground = Muted;
        _workspace.MaxLines = 1;
        _workspace.TextWrapping = TextWrapping.NoWrap;
        _workspace.TextTrimming = TextTrimming.CharacterEllipsis;
        var openFolder = FlatTool("打开文件夹 (Ctrl+O)", Arc.ArcIcons.FolderOpen, OpenFolderCommand);
        openFolder.HorizontalAlignment = HorizontalAlignment.Right;
        var workspaceBar = Columns("*,Auto", _workspace, openFolder);
        // 左组：保存、恢复素模、重载、恢复内置包；右组：撤销、重做、收起。全部为扁平图标按钮。
        var save = FlatTool("保存 (Ctrl+S)", Arc.ArcIcons.Download, SaveCommand);
        _dirtyDot.Width = _dirtyDot.Height = 7;
        _dirtyDot.CornerRadius = new CornerRadius(4);
        _dirtyDot.Background = Teal;
        _dirtyDot.VerticalAlignment = VerticalAlignment.Top;
        _dirtyDot.HorizontalAlignment = HorizontalAlignment.Right;
        _dirtyDot.Margin = new Thickness(0, 4, 2, 0);
        _dirtyDot.IsVisible = false;
        ToolTip.SetTip(_dirtyDot, "有未保存的修改");
        var saveHost = new Grid { Width = 36, Height = 36 };
        saveHost.Children.Add(save);
        saveHost.Children.Add(_dirtyDot);
        var reset = FlatTool("恢复素模", Arc.ArcIcons.RotateCcw, RestoreMannequin);
        ToolTip.SetTip(reset, "清空本角色的全部穿戴和试穿，保留体型、动画和视角");
        var reload = FlatTool("重载工作包 (Ctrl+R)", Arc.ArcIcons.RefreshCw, ReloadCommand);
        var defaults = FlatTool("恢复内置包", Arc.ArcIcons.RotateCcw, DefaultsCommand);
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        left.Children.Add(CameraMenu());
        left.Children.Add(saveHost);
        left.Children.Add(reset);
        left.Children.Add(reload);
        left.Children.Add(defaults);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        right.Children.Add(_undo);
        right.Children.Add(_redo);
        right.Children.Add(FlatTool("收起工作台 (F6)", Arc.ArcIcons.PanelRightClose, Fold));
        _navigation = CreateNavigation();
        _navigation.VerticalAlignment = VerticalAlignment.Stretch;
        _navigation.HorizontalAlignment = HorizontalAlignment.Stretch;
        _trialName.Foreground = Teal;
        _trialName.MaxLines = 1;
        _trialName.TextTrimming = TextTrimming.CharacterEllipsis;
        _trialBar.Child = Columns("*,Auto,Auto", _trialName,
            FlatTool("确认穿戴", Arc.ArcIcons.Check, ConfirmTrial),
            FlatTool("取消试穿", Arc.ArcIcons.X, CancelTrial));
        _trialBar.IsVisible = false;
        // 标题区放工作区条与操作按钮；竖向导航移到内容区左侧，与页面并排。
        var header = Stack(workspaceBar, Columns("*,Auto", left, right), _trialBar);
        header.Margin = new Thickness(8, 6, 8, 0);
        header.Spacing = 6;
        return header;
    }

    private StackPanel Footer()
    {
        _renderer.IsVisible = false;
        _message.IsVisible = !string.IsNullOrEmpty(_message.Text);
        _source.MaxLines = _clock.MaxLines = 1;
        _source.TextTrimming = _clock.TextTrimming = TextTrimming.CharacterEllipsis;
        _message.MaxLines = _renderer.MaxLines = 2;
        _message.TextTrimming = _renderer.TextTrimming = TextTrimming.CharacterEllipsis;
        _renderer.Foreground = Error;
        _clock.IsVisible = false;
        var footer = Stack(_renderer, _message);
        footer.Spacing = 4;
        footer.Margin = new Thickness(8, 0, 8, 6);
        return footer;
    }

    // 展开 / 收起使用水平位移 + 透明度过渡（缓出），不阻塞 UI 线程。
    private void Fold()
    {
        EndShapeGesture();
        if (_panelAnimating) return;
        _panelAnimating = true;
        bool open = !_panelOpen;
        _panelOpen = open;
        _open.IsVisible = false;
        double target = open ? 0 : _panel.Bounds.Width > 0 ? _panel.Bounds.Width : _panelWidth;
        if (!open) _scene.ReservePanel(0);
        if (open)
        {
            _panel.IsVisible = true;
            _panel.Margin = new Thickness(target, 0, 0, 0);
            _panel.Opacity = 0;
        }
        var margin = _panel.Margin;
        var opacity = _panel.Opacity;
        var animation = new Avalonia.Animation.Animation
        {
            Duration = TimeSpan.FromMilliseconds(PanelDurationMs),
            Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
            Children =
            {
                new Avalonia.Animation.KeyFrame
                {
                    Cue = new Avalonia.Animation.Cue(0),
                    Setters =
                    {
                        new Setter(MarginProperty, margin),
                        new Setter(OpacityProperty, opacity)
                    }
                },
                new Avalonia.Animation.KeyFrame
                {
                    Cue = new Avalonia.Animation.Cue(1),
                    Setters =
                    {
                        new Setter(MarginProperty, open ? default : new Thickness(target, 0, 0, 0)),
                        new Setter(OpacityProperty, open ? 1 : 0)
                    }
                }
            }
        };
        _ = Animate();
        async Task Animate()
        {
            try { await animation.RunAsync(_panel); }
            catch (Exception ex) { Notice($"面板动效中断：{ex.Message}", true); }
            _panelAnimating = false;
            if (open)
            {
                _panel.Margin = default;
                _panel.Opacity = 1;
                _scene.ReservePanel(_panelWidth);
                SelectPage(_tab, focus: true);
            }
            else
            {
                // 收起后让出宽度，视口占满，人物回到画面中央。
                _panel.IsVisible = false;
                _scene.ReservePanel(0);
                _open.IsVisible = true;
                _scene.View.Focus();
            }
        }
    }

    private void DrawPage()
    {
        _page.Children.Clear();
        _sample = null;
        _weight = null;
        _targetTime = null;
        switch (_tab)
        {
            case 0: ModelPage(); break;
            case 1: FacePage(); break;
            case 2: ExpressionPage(); break;
            case 3: HairPage(); break;
            case 9: OutfitPage(); break;
            case 10: AnimationPage(); break;
            case 11: ScenePage(); break;
            default: WardrobePage(); break;
        }
    }

    private void Refresh(bool rebuild = true)
    {
        _scene.Show(_trial ?? Actor, Pack.Parts, Player);
        if (rebuild) DrawPage();
        _undo.IsEnabled = _editor.CanUndo;
        _redo.IsEnabled = _editor.CanRedo;
        _workspace.Text = $"工作区：{_store.DisplayName}";
        ToolTip.SetTip(_workspace, _store.Folder);
        string wear = Actor.Wear.Length == 0 ? "素模" : $"穿戴 {Actor.Wear.Length} 件";
        _source.Text = (_editor.Dirty ? "未保存 · " : "") + $"{Actor.Name} · {wear} · {_origin}";
        _trialBar.IsVisible = _trial is not null;
        _dirtyDot.IsVisible = _editor.Dirty;
        ToolTip.SetTip(_source, _store.FileName);
        UpdateClock();
    }

    private void Add(params Control[] controls)
    {
        foreach (var control in controls) _page.Children.Add(control);
    }

    private void Notice(string text = "", bool error = false)
    {
        _message.Text = text;
        _message.IsVisible = text.Length > 0;
        _message.Foreground = error ? Error : Teal;
        ToolTip.SetTip(_message, text);
    }

    private void Change(Action action, bool rebuild = true, string feedback = "")
    {
        try
        {
            action();
            _trial = null;
            Notice(feedback);
            Refresh(rebuild);
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or OverflowException)
        {
            Notice(ex.Message, true);
        }
    }
}
