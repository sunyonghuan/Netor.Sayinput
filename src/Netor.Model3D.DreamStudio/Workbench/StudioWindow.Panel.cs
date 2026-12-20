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
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = IsShapeMesh ? 0 : 2 };
        left.Children.Add(CameraMenu());
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = IsShapeMesh ? 0 : 2 };
        if (IsReference)
        {
            left.Children.Add(FlatTool("重读参考网格 (Ctrl+R)", Arc.ArcIcons.RefreshCw, ReloadReference));
            if (IsShapeMesh)
            {
                _openPreset = FlatTool("载入预设", Arc.ArcIcons.FolderOpen, LoadShapeCommand);
                _savePreset = FlatTool("另存预设", Arc.ArcIcons.Download, SaveShapeCommand);
                _shapeDirtyDot = new Border
                {
                    Width = 7, Height = 7, CornerRadius = new CornerRadius(4),
                    Background = Teal, HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 2, 0),
                    IsVisible = false, IsHitTestVisible = false
                };
                ToolTip.SetTip(_shapeDirtyDot, "有未保存的参数修改");
                _savePresetHost = new Grid { Width = 36, Height = 36 };
                _savePresetHost.Children.Add(_savePreset);
                _savePresetHost.Children.Add(_shapeDirtyDot);
                ToolTip.SetTip(_openPreset, "载入预设 (Ctrl+O) · 本模型的 .shape.json");
                ToolTip.SetTip(_savePreset, "另存预设 (Ctrl+Shift+S) · 仅保存参数，不修改模型");
                left.Children.Add(_openPreset);
                left.Children.Add(_savePresetHost);
            }
        }
        else
            AddEditingTools(left);
        if (IsShapeMesh)
            AddHistoryTools(right, () => MoveShapeHistory(redo: false), () => MoveShapeHistory(redo: true));
        else if (!IsReference)
            AddHistoryTools(right, () => Change(Editor.Undo), () => Change(Editor.Redo));
        right.Children.Add(FlatTool("收起工作台 (F6)", Arc.ArcIcons.PanelRightClose, Fold));
        _navigation = CreateNavigation();
        _navigation.VerticalAlignment = VerticalAlignment.Stretch;
        _navigation.HorizontalAlignment = HorizontalAlignment.Stretch;
        _trialBar.IsVisible = false;
        // 标题区放工作区条与操作按钮；竖向导航移到内容区左侧，与页面并排。
        var header = Stack(Columns("*,Auto", left, right), _trialBar);
        header.Margin = new Thickness(8, 6, 8, 0);
        header.Spacing = 6;
        return header;
    }

    private void AddHistoryTools(StackPanel right, Action undo, Action redo)
    {
        _undo = FlatTool("撤销 (Ctrl+Z)", Arc.ArcIcons.Undo2, undo);
        _redo = FlatTool("重做 (Ctrl+Y)", Arc.ArcIcons.Redo2, redo);
        right.Children.Add(_undo);
        right.Children.Add(_redo);
    }

    private void AddEditingTools(StackPanel left)
    {
        // 仅工作包模式提供保存、恢复素模、重载、恢复内置包与试穿。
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
        left.Children.Add(saveHost);
        left.Children.Add(reset);
        left.Children.Add(reload);
        left.Children.Add(defaults);
        _trialName.Foreground = Teal;
        _trialName.MaxLines = 1;
        _trialName.TextTrimming = TextTrimming.CharacterEllipsis;
        _trialBar.Child = Columns("*,Auto,Auto", _trialName,
            FlatTool("确认穿戴", Arc.ArcIcons.Check, ConfirmTrial),
            FlatTool("取消试穿", Arc.ArcIcons.X, CancelTrial));
    }

    private Arc.Button? _openPreset, _savePreset;
    private Border? _shapeDirtyDot;
    private Grid? _savePresetHost;

    private void UpdateShapeDirtyIndicator()
    {
        if (_shapeDirtyDot is not null) _shapeDirtyDot.IsVisible = IsShapeMesh && _shapePresetState.Dirty;
    }

    private StackPanel Footer()
    {
        _renderer.IsVisible = false;
        _source.MaxLines = _clock.MaxLines = 1;
        _source.TextTrimming = _clock.TextTrimming = TextTrimming.CharacterEllipsis;
        _renderer.MaxLines = 2;
        _renderer.TextTrimming = TextTrimming.CharacterEllipsis;
        _renderer.Foreground = Error;
        _clock.IsVisible = false;
        var footer = Stack(_renderer);
        if (IsReference)
        {
            _message.MaxLines = 3;
            _message.TextTrimming = TextTrimming.CharacterEllipsis;
            footer.Children.Add(_message);
        }
        else
        {
            var openMesh = ActionButton("打开 OBJ 调参", OpenMeshCommand);
            ToolTip.SetTip(openMesh, "Ctrl+Shift+O · 在独立窗口调参，保留当前工作区");
            footer.Children.Add(openMesh);
        }
        footer.Spacing = 4;
        footer.Margin = new Thickness(8, 0, 8, 6);
        return footer;
    }

    // 展开 / 收起使用水平位移 + 透明度过渡（缓出），不阻塞 UI 线程。
    private void Fold()
    {
        if (_panelAnimating || _closing) return;
        EndShapeGesture();
        _panelAnimating = true;
        bool open = !_panelOpen;
        _panelOpen = open;
        if (IsShapeMesh) UpdateShapeControls();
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
            catch (Exception ex)
            {
                if (!_closing) Notice($"面板动效中断：{ex.Message}", true);
            }
            if (_closing) return;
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
        if (IsShapeMesh)
        {
            // 旧滑块失焦和延迟回调不能再写回重建后的页面。
            CancelBodyPreview();
            _shape = null;
        }
        _page.Children.Clear();
        if (IsReference)
        {
            if (IsShapeMesh && _tab is 0 or 1)
            {
                if (_tab == 0) ModelPage();
                else FacePage();
            }
            else if (!IsShapeMesh || _tab == SceneTab) ScenePage();
            if (IsShapeMesh) UpdateShapeControls();
            return;
        }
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
            case SceneTab: ScenePage(); break;
            default: WardrobePage(); break;
        }
    }

    private void Refresh(bool rebuild = true)
    {
        _scene.Show(_trial ?? Actor, Pack.Parts, Player, Store.CurrentBody);
        if (rebuild) DrawPage();
        if (_undo is not null) _undo.IsEnabled = Editor.CanUndo;
        if (_redo is not null) _redo.IsEnabled = Editor.CanRedo;
        _workspace.Text = $"工作区：{Store.DisplayName}";
        ToolTip.SetTip(_workspace, Store.Folder);
        string wear = Actor.Wear.Length == 0 ? "素模" : $"穿戴 {Actor.Wear.Length} 件";
        _source.Text = (Editor.Dirty ? "未保存 · " : "") + $"{Actor.Name} · {wear} · {_origin}";
        _trialBar.IsVisible = _trial is not null;
        _dirtyDot.IsVisible = Editor.Dirty;
        ToolTip.SetTip(_source, Store.FileName);
        UpdateClock();
    }

    private void Add(params Control[] controls)
    {
        foreach (var control in controls) _page.Children.Add(control);
    }

    private void Notice(string text = "", bool error = false)
    {
        if (text.Length == 0) return;
        Arc.Toast.Show(this, text, error ? Arc.ToastKind.Error : Arc.ToastKind.Info, duration: TimeSpan.FromMilliseconds(1600));
        if (Arc.ToastHost.GetStack(this) is { } stack)
            stack.Position = Arc.ToastStackPosition.BottomRight;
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
