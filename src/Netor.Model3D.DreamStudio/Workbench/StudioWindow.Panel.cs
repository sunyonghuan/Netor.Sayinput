using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Arc = TKCode.Arc;
using Netor.Model3D.DreamStudio.Storage;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;
using static Netor.Model3D.DreamStudio.Workbench.StudioPalette;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private const int PanelWidth = 348;
    private const int PanelMargin = 16;
    private readonly TextBlock _trialName = Label("", 12, true);

    private void CreatePanel()
    {
        _panel.HorizontalAlignment = HorizontalAlignment.Right;
        _panel.Margin = new Thickness(PanelMargin);
        _panel.Width = PanelWidth;
        _panel.Background = Glass;
        // 玻璃空白也参与命中，面板手势不进入视口。
        _panel.AddHandler(PointerWheelChangedEvent, (_, e) => e.Handled = true,
            Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        _panel.BorderBrush = Edge;
        _panel.BorderThickness = new Thickness(1);
        _panel.CornerRadius = new CornerRadius(12);
        _scene.ReservePanel(PanelWidth + PanelMargin);
        var header = Header();
        var footer = Footer();
        _scroll.Content = _page;
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _page.Margin = new Thickness(0, 4, 12, 8);
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 6 };
        Grid.SetRow(_scroll, 1);
        Grid.SetRow(footer, 2);
        layout.Children.Add(header);
        layout.Children.Add(_scroll);
        layout.Children.Add(footer);
        _panel.Child = new Border
        {
            BorderBrush = Highlight, BorderThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8), Child = layout
        };
    }

    private StackPanel Header()
    {
        var fold = Tool("收起工作台 (F6)", Arc.ArcIcons.PanelRightClose, Fold);
        var heading = Columns("*,Auto,Auto,Auto", Label("DreamStudio", 20, true), _undo, _redo, fold);
        var save = ActionButton("保存", SaveCommand, true);
        var reset = ActionButton("恢复素模", RestoreMannequin);
        ToolTip.SetTip(reset, "清空本角色的全部穿戴和试穿，保留体型、动画和视角");
        var reload = Tool("重载工作包 (Ctrl+R)", Arc.ArcIcons.RefreshCw, ReloadCommand);
        var defaults = Tool("恢复内置包", Arc.ArcIcons.RotateCcw, DefaultsCommand);
        var actions = Columns("*,*,Auto,Auto", save, reset, reload, defaults);
        var navigation = CreateNavigation();
        _trialName.Foreground = Teal;
        _trialName.MaxLines = 1;
        _trialName.TextTrimming = TextTrimming.CharacterEllipsis;
        _trialBar.Child = Columns("*,Auto,Auto", _trialName, ActionButton("确认穿戴", ConfirmTrial),
            ActionButton("取消试穿", CancelTrial));
        _trialBar.IsVisible = false;
        var header = Stack(heading, _source, actions, navigation, _trialBar);
        header.Spacing = 4;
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
        var transport = Row(ActionButton("挥袖", () => Wave(false)), ActionButton("810 ms", () => Wave(true)),
            ActionButton("换左袖", SwapLeft), ActionButton("暂停/继续", TogglePlay));
        var footer = Stack(_renderer, _message, _clock, transport);
        footer.Spacing = 4;
        return footer;
    }

    private void Fold()
    {
        EndShapeGesture();
        _panel.IsVisible = !_panel.IsVisible;
        _open.IsVisible = !_panel.IsVisible;
        _scene.ReservePanel(_panel.IsVisible ? PanelWidth + PanelMargin : 0);
        if (_open.IsVisible) _scene.View.Focus();
        else SelectPage(_tab, focus: true);
    }

    private void DrawPage()
    {
        _page.Children.Clear();
        _timeline = null;
        _sample = null;
        _weight = null;
        _targetTime = null;
        switch (_tab)
        {
            case 0: ModelPage(); break;
            case 1: FacePage(); break;
            case 2: ExpressionPage(); break;
            case 8: OutfitPage(); break;
            case 9: AnimationPage(); break;
            case 10: ScenePage(); break;
            default: WardrobePage(); break;
        }
    }

    private void Refresh(bool rebuild = true)
    {
        _scene.Show(_trial ?? Actor, Pack.Parts, Player);
        if (rebuild) DrawPage();
        _undo.IsEnabled = _editor.CanUndo;
        _redo.IsEnabled = _editor.CanRedo;
        string wear = Actor.Wear.Length == 0 ? "素模" : $"穿戴 {Actor.Wear.Length} 件";
        _source.Text = (_editor.Dirty ? "未保存 · " : "") + $"{Actor.Name} · {wear} · {_origin}";
        _trialBar.IsVisible = _trial is not null;
        ToolTip.SetTip(_source, StudioPackageStore.FileName);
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
