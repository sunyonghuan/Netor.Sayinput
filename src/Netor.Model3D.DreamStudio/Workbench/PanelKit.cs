using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Media;
using Arc = TKCode.Arc;
using static Netor.Model3D.DreamStudio.Workbench.StudioPalette;

namespace Netor.Model3D.DreamStudio.Workbench;

internal static class PanelKit
{
    public static TextBlock Label(string text, double size = 13, bool bold = false) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size,
        FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
        Foreground = bold ? Ink : Muted, VerticalAlignment = VerticalAlignment.Center
    };

    // 与左侧栏目同字号、不加粗，避免标题比选项卡更大。
    public static TextBlock Plain(string text)
    {
        var label = Label(text, 12);
        label.Foreground = Ink;
        return label;
    }

    public static StackPanel Stack(params Control[] children)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    public static Grid Row(params Control[] children) =>
        Columns(string.Join(",", children.Select(_ => "*")), children);

    public static Grid Columns(string widths, params Control[] children)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(widths), ColumnSpacing = 6 };
        for (int i = 0; i < children.Length; i++)
        {
            Grid.SetColumn(children[i], i);
            grid.Children.Add(children[i]);
        }
        return grid;
    }

    public static Arc.Button ActionButton(string text, Action? action, bool primary = false)
    {
        var button = new Arc.Button
        {
            Content = text, Size = Arc.ControlSize.Small, FontSize = 13,
            Variant = primary ? Arc.ButtonVariant.Primary : Arc.ButtonVariant.Secondary,
            Padding = new Thickness(6, 0), MinWidth = 0, MinHeight = 0, Height = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center
        };
        AutomationProperties.SetName(button, text);
        if (action is not null) button.Click += (_, _) => action();
        return button;
    }

    public static Arc.Button Tool(string name, Geometry icon, Action? action = null)
    {
        var button = ActionButton(name, action);
        button.Content = new Arc.ArcGlyph
        {
            Data = icon, Size = 16, StrokeThickness = 1.75,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        button.Width = 36;
        button.Padding = default;
        button.Variant = Arc.ButtonVariant.Text;
        ToolTip.SetTip(button, name);
        return button;
    }

    // 扁平工具按钮：透明底、无圆角实底，仅在悬停或按下时显示高亮；用于标题区和导航。
    public static Arc.Button FlatTool(string name, Geometry icon, Action? action = null)
    {
        var button = Tool(name, icon, action);
        button.Background = Brushes.Transparent;
        button.BorderBrush = Brushes.Transparent;
        button.CornerRadius = new CornerRadius(0);
        button.IsPressScaleEnabled = false;
        button.PropertyChanged += (_, e) =>
        {
            if (e.Property == InputElement.IsPointerOverProperty || e.Property == Button.IsPressedProperty)
                button.Background = button.IsPointerOver || button.IsPressed
                    ? new SolidColorBrush(Color.Parse("#26FFFFFF")) : Brushes.Transparent;
        };
        return button;
    }

    // 扁平文字按钮：与 FlatTool 同样的透明底，用于“保存”等需要文字的操作。
    public static Arc.Button FlatAction(string text, Action? action = null)
    {
        var button = ActionButton(text, action);
        button.Variant = Arc.ButtonVariant.Text;
        button.Background = Brushes.Transparent;
        button.BorderBrush = Brushes.Transparent;
        button.CornerRadius = new CornerRadius(0);
        button.IsPressScaleEnabled = false;
        button.PropertyChanged += (_, e) =>
        {
            if (e.Property == InputElement.IsPointerOverProperty || e.Property == Button.IsPressedProperty)
                button.Background = button.IsPointerOver || button.IsPressed
                    ? new SolidColorBrush(Color.Parse("#26FFFFFF")) : Brushes.Transparent;
        };
        return button;
    }

    public static Arc.SegmentedControl Choices(string name, string[] labels, int selected, Action<int> choose)
    {
        var options = new Arc.SegmentedControl
        {
            ItemsSource = labels.Select((label, i) => new Arc.SegmentedOption { Label = label, Value = i }).ToArray(),
            SelectedIndex = selected, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(options, name);
        options.SelectionChanged += (_, e) =>
        {
            if (e.Source == options && options.SelectedIndex >= 0) choose(options.SelectedIndex);
        };
        return options;
    }

    public static Arc.Switch Toggle(string name, bool enabled, Action<bool> change)
    {
        var toggle = new Arc.Switch { IsChecked = enabled, Content = name, FontSize = 13 };
        AutomationProperties.SetName(toggle, name);
        toggle.IsCheckedChanged += (_, _) => change(toggle.IsChecked == true);
        return toggle;
    }

    public static Arc.Slider Range(string name, double min, double max, double initial, double step, Action<double> change)
    {
        var slider = new Arc.Slider
        {
            Minimum = min, Maximum = max, Value = initial, SmallChange = step, LargeChange = 10 * step,
            IsValueVisible = false, MinHeight = 0, Height = 32, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(slider, name);
        slider.ValueChanged += (_, e) => change(Math.Clamp(Math.Round(e.NewValue / step) * step, min, max));
        return slider;
    }

    public static Arc.Input Field(string name, string text)
    {
        var field = new Arc.Input
        {
            Text = text, Placeholder = name, Size = Arc.ControlSize.Small,
            MinWidth = 0, MinHeight = 0, Height = 36, MaxHeight = 36, FontSize = 13
        };
        AutomationProperties.SetName(field, name);
        ToolTip.SetTip(field, name);
        return field;
    }
}
