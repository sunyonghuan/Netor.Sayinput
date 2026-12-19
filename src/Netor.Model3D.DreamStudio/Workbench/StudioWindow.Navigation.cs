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
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;
using static Netor.Model3D.DreamStudio.Workbench.StudioPalette;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed partial class StudioWindow
{
    private readonly ScrollViewer _navigationScroll = new()
    {
        Background = Brushes.Transparent,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
    };

    private Grid CreateNavigation()
    {
        // Arc 1.3.0 的默认轨道、滑块及溢出按钮使用实底和边缘蒙版。
        // 仅替换局部承载模板，保留真实 Tabs/TabItem、UIA 选择与键盘管线。
        _tabs.Template = new FuncControlTemplate<Arc.Tabs>((_, scope) =>
        {
            var presenter = new ItemsPresenter
            {
                Name = "PART_ItemsPresenter",
                ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 4
                })
            };
            scope.Register("PART_ItemsPresenter", presenter);
            _navigationScroll.Content = presenter;
            return _navigationScroll;
        });
        _tabs.Background = Brushes.Transparent;
        _tabs.ActivationMode = Arc.TabsActivationMode.Automatic;
        AutomationProperties.SetName(_tabs, "工作台栏目");
        Geometry[] icons = [Arc.ArcIcons.User, Arc.ArcIcons.Fingerprint, Arc.ArcIcons.Smile,
            Arc.ArcIcons.Columns2, Arc.ArcIcons.Rows2, Arc.ArcIcons.Star, Arc.ArcIcons.Tag,
            Arc.ArcIcons.Move, Arc.ArcIcons.Layers, Arc.ArcIcons.Play, Arc.ArcIcons.Box];
        var menu = new MenuFlyout();
        for (int i = 0; i < _titles.Length; i++)
        {
            int index = i;
            var tab = new Arc.TabItem
            {
                Header = _titles[i], FontSize = 13, Foreground = Ink,
                MinWidth = 0, MinHeight = 0, Height = 32,
                Padding = new Thickness(8, 4),
                Template = NavigationTabTemplate(_titles[i], icons[i])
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
                Setters = { new Setter(TemplatedControl.BackgroundProperty, Selected) }
            });
            AutomationProperties.SetName(tab, _titles[i]);
            ToolTip.SetTip(tab, _titles[i]);
            tab.GotFocus += (_, _) => RevealPage(index);
            _tabs.Items.Add(tab);
            var item = new MenuItem { Header = _titles[i], Icon = NavigationGlyph(icons[i]) };
            AutomationProperties.SetName(item, _titles[i]);
            item.Click += (_, _) => SelectPage(index, focus: true);
            menu.Items.Add(item);
        }
        _tabs.SelectedIndex = _tab;
        _tabs.SelectionChanged += (_, e) =>
        {
            if (e.Source == _tabs && _tabs.SelectedIndex >= 0)
                SelectPage(_tabs.SelectedIndex);
        };
        var previous = NavigationTool("向前查看栏目", Arc.ArcIcons.ChevronLeft,
            () => _navigationScroll.Offset -= new Vector(_navigationScroll.Viewport.Width * .75, 0));
        var next = NavigationTool("向后查看栏目", Arc.ArcIcons.ChevronRight,
            () => _navigationScroll.Offset += new Vector(_navigationScroll.Viewport.Width * .75, 0));
        var directory = NavigationTool("全部栏目", Arc.ArcIcons.List);
        directory.Flyout = menu;
        _navigationScroll.ScrollChanged += (_, e) =>
        {
            UpdateArrows();
            if (e.ExtentDelta.X != 0 || e.ViewportDelta.X != 0) RevealPage(_tab);
        };
        _navigationScroll.SizeChanged += (_, _) => { UpdateArrows(); RevealPage(_tab); };
        void UpdateArrows()
        {
            previous.IsEnabled = _navigationScroll.Offset.X > .5;
            next.IsEnabled = _navigationScroll.Offset.X + _navigationScroll.Viewport.Width < _navigationScroll.Extent.Width - .5;
        }
        return Columns("Auto,*,Auto,Auto", previous, _tabs, next, directory);
    }

    private static FuncControlTemplate<Arc.TabItem> NavigationTabTemplate(string title, Geometry icon) => new((tab, _) =>
    {
        var text = Label(title);
        text.Foreground = Ink;
        text.TextWrapping = TextWrapping.NoWrap;
        var content = Columns("16,Auto", NavigationGlyph(icon), text);
        content.IsHitTestVisible = false;
        var frame = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 4), Child = content };
        frame.Bind(Border.BackgroundProperty, tab.GetObservable(TemplatedControl.BackgroundProperty));
        var selected = new Border
        {
            Background = Teal, Height = 2, Margin = new Thickness(8, 0),
            VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false
        };
        selected.Bind(IsVisibleProperty, tab.GetObservable(Arc.TabItem.IsSelectedProperty));
        var focus = new Border
        {
            BorderBrush = Teal, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Margin = new Thickness(1), IsHitTestVisible = false
        };
        focus.Bind(IsVisibleProperty, tab.GetObservable(IsFocusedProperty));
        return new Grid { Background = Brushes.Transparent, Children = { frame, selected, focus } };
    });

    private static Arc.ArcGlyph NavigationGlyph(Geometry icon) => new()
    {
        Data = icon, Size = 16, StrokeThickness = 1.75, Foreground = Ink,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    private static Arc.Button NavigationTool(string title, Geometry icon, Action? action = null)
    {
        var button = Tool(title, icon, action);
        button.Width = button.Height = 32;
        button.Background = Brushes.Transparent;
        button.BorderBrush = Brushes.Transparent;
        button.Foreground = Ink;
        // Arc Text 的按下态默认降低整个按钮透明度，栏目必须始终保持实色字。
        button.Opacity = 1;
        button.IsPressScaleEnabled = false;
        button.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsPointerOverProperty || e.Property == Avalonia.Controls.Button.IsPressedProperty)
                button.Background = button.IsPointerOver || button.IsPressed ? Highlight : Brushes.Transparent;
        };
        return button;
    }

    private void SelectPage(int index, bool focus = false)
    {
        if (index < 0 || index >= _titles.Length) return;
        if (_tab != index)
        {
            EndShapeGesture();
            _tab = index;
            DrawPage();
            _scroll.Offset = default;
        }
        if (_tabs.SelectedIndex != index) _tabs.SelectTab(index);
        if (focus) _tabs.ContainerFromIndex(index)?.Focus(NavigationMethod.Directional);
        RevealPage(index);
    }

    private void RevealPage(int index)
    {
        if (_tabs.ContainerFromIndex(index) is not { } tab || tab.Bounds.Width <= 0) return;
        if (tab.TranslatePoint(default, _navigationScroll) is not { } point) return;
        double delta = point.X < 0 ? point.X : Math.Max(0, point.X + tab.Bounds.Width - _navigationScroll.Viewport.Width);
        if (Math.Abs(delta) > .5) _navigationScroll.Offset += new Vector(delta, 0);
    }
}
