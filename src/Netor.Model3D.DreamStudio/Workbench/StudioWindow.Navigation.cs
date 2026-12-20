using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Arc = TKCode.Arc;
using Netor.Model3D.DreamStudio.Model;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;
using static Netor.Model3D.DreamStudio.Workbench.StudioPalette;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private readonly ScrollViewer _navigationScroll = new()
    {
        Background = Brushes.Transparent,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Hidden
    };

    private const int SceneTab = 11;

    private bool PageEnabled(int index) => !IsShapeMesh || index is 0 or 1 or SceneTab;

    private Control CreateNavigation()
    {
        // Arc 1.3.0 的默认轨道、滑块及溢出按钮使用实底和边缘蒙版。
        // 仅替换局部承载模板，保留真实 Tabs/TabItem、UIA 选择与键盘管线。
        _tabs.Template = new FuncControlTemplate<Arc.Tabs>((_, scope) =>
        {
            var presenter = new ItemsPresenter
            {
                Name = "PART_ItemsPresenter",
                ItemsPanel = new FuncTemplate<Panel?>(() => new UniformGrid
                {
                    Columns = 1, Rows = _titles.Length
                })
            };
            scope.Register("PART_ItemsPresenter", presenter);
            return presenter;
        });
        _tabs.Background = Brushes.Transparent;
        _tabs.ActivationMode = Arc.TabsActivationMode.Automatic;
        AutomationProperties.SetName(_tabs, "工作台栏目");
        for (int i = 0; i < _titles.Length; i++)
        {
            int index = i;
            var tab = new Arc.TabItem
            {
                Header = _titles[i], FontSize = 12, Foreground = Ink,
                MinWidth = 0, MinHeight = 0,
                Padding = new Thickness(6, 4),
                Template = NavigationTabTemplate(_titles[i])
            };
            tab.Styles.Add(new Style(s => s.OfType<Arc.TabItem>())
            {
                Setters = { new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent) }
            });
            tab.Styles.Add(new Style(s => s.OfType<Arc.TabItem>().Class(":pointerover"))
            {
                Setters = { new Setter(TemplatedControl.BackgroundProperty, Highlight) }
            });
            tab.Styles.Add(new Style(s => s.OfType<Arc.TabItem>().Class(":pressed"))
            {
                Setters = { new Setter(TemplatedControl.BackgroundProperty, Highlight) }
            });
            tab.Styles.Add(new Style(s => s.OfType<Arc.TabItem>().Class(":selected"))
            {
                // Selected 是 StudioWindow.Animation 中的 Clip 属性，会遮蔽同名画刷，必须显式限定
                Setters = { new Setter(TemplatedControl.BackgroundProperty, StudioPalette.Selected) }
            });
            string title = _titles[i];
            if (!PageEnabled(index))
            {
                tab.IsEnabled = false;
                title += "（未绑定）";
            }
            AutomationProperties.SetName(tab, title);
            ToolTip.SetTip(tab, title);
            tab.GotFocus += (_, _) => RevealPage(index);
            _tabs.Items.Add(tab);
        }
        _tabs.SelectedIndex = _tab;
        _tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source == _tabs && _tabs.SelectedIndex >= 0)
                SelectPage(_tabs.SelectedIndex);
        };
        // 栏目按面板可用高度均分，铺满整列，不再提供上下翻页和下拉目录。
        _panel.SizeChanged += (_, _) => FitTabs();
        return _tabs;
    }

    private static FuncControlTemplate<Arc.TabItem> NavigationTabTemplate(string title) => new((tab, _) =>
    {
        var text = Label(title, 12);
        text.Foreground = tab.IsEnabled ? Ink : Muted;
        text.TextWrapping = TextWrapping.NoWrap;
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.VerticalAlignment = VerticalAlignment.Center;
        var content = new Border { Child = text, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
        content.IsHitTestVisible = false;
        var frame = new Border { CornerRadius = new CornerRadius(0), Padding = new Thickness(2, 0), Child = content };
        frame.Bind(Border.BackgroundProperty, tab.GetObservable(TemplatedControl.BackgroundProperty));
        var selected = new Border
        {
            Background = Teal, Width = 3, Margin = new Thickness(0, 6),
            HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false
        };
        selected.Bind(IsVisibleProperty, tab.GetObservable(Arc.TabItem.IsSelectedProperty));
        var focus = new Border
        {
            BorderBrush = Teal, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(0),
            Margin = new Thickness(1), IsHitTestVisible = false
        };
        focus.Bind(IsVisibleProperty, tab.GetObservable(IsFocusedProperty));
        return new Grid { Background = Brushes.Transparent, Children = { frame, selected, focus } };
    });


    private static Arc.Button NavigationTool(string title, Geometry icon, Action? action = null)
    {
        var button = FlatTool(title, icon, action);
        button.Width = button.Height = 32;
        button.Foreground = Ink;
        return button;
    }

    private void SelectPage(int index, bool focus = false)
    {
        if (_closing || index < 0 || index >= _titles.Length) return;
        if (!PageEnabled(index))
        {
            if (_tabs.SelectedIndex != _tab) _tabs.SelectTab(_tab);
            return;
        }
        if (_tab != index)
        {
            EndShapeGesture();
            _tab = index;
            if (IsShapeMesh && _shapeLoaded)
            {
                if (index == 1) _scene.FocusFace(true);
                else if (index == 0) _scene.FocusFace(false);
            }
            if (IsShapeMesh && index == 1 && _activeGroup is not (BodyGroup.Contour or BodyGroup.JawEar or
                    BodyGroup.Eyes or BodyGroup.Nose or BodyGroup.Lips)) _activeGroup = BodyGroup.Contour;
            if (IsShapeMesh && index == 0 && _activeGroup is not (BodyGroup.Form or BodyGroup.Trunk or BodyGroup.Legs))
                _activeGroup = BodyGroup.Form;
            DrawPage();
            _scroll.Offset = default;
        }
        if (_tabs.SelectedIndex != index) _tabs.SelectTab(index);
        if (focus) _tabs.ContainerFromIndex(index)?.Focus(NavigationMethod.Directional);
        RevealPage(index);
    }

    private void FitTabs()
    {
        if (_titles.Length == 0 || _panel.Bounds.Height <= 0) return;
        // 页眉约 48、页脚约 90，剩余高度由 11 个栏目均分。
        double height = Math.Max(28, Math.Floor((_panel.Bounds.Height - 150) / _titles.Length));
        foreach (var item in _tabs.Items)
            if (item is Control tab) tab.Height = height;
    }

    private void RevealPage(int index)
    {
        // 栏目已均分铺满可用高度，不再滚动定位。
    }
}
