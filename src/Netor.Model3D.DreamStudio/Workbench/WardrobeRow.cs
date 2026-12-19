using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Netor.Model3D.DreamStudio.Model;
using static Netor.Model3D.DreamStudio.Workbench.PanelKit;
using static Netor.Model3D.DreamStudio.Workbench.StudioPalette;

namespace Netor.Model3D.DreamStudio.Workbench;

internal sealed record WardrobeRow(Part[] Parts, string Name, string Detail, bool Active, string State, Action Choose)
{
    public static ItemsControl List(string title, List<WardrobeRow> rows)
    {
        var list = new ItemsControl
        {
            ItemsSource = rows,
            ItemTemplate = new FuncDataTemplate<WardrobeRow>((item, _) => item.Create())
        };
        if (rows.Count > 50)
            list.ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel());
        AutomationProperties.SetName(list, title + "列表");
        return list;
    }

    private Control Create()
    {
        var state = Label(State, 12, true);
        state.Foreground = Active ? Teal : Muted;
        var title = Label(Name, 14, true);
        var hint = Label(Detail, 12);
        title.MaxLines = hint.MaxLines = 1;
        title.TextTrimming = hint.TextTrimming = TextTrimming.CharacterEllipsis;
        var text = Stack(title, hint);
        text.Spacing = 2;
        text.VerticalAlignment = VerticalAlignment.Center;
        var content = Columns("48,*,Auto", new WardrobeThumbnail(Parts), text, state);
        // Arc 的按钮内容宿主会居中测量；让图文层随整行布局，命中、悬停和键盘激活仍由按钮处理。
        content.IsHitTestVisible = false;
        content.Margin = new Thickness(8, 0);
        var button = ActionButton(Name, Choose);
        button.Content = null;
        button.Height = 60;
        button.Variant = TKCode.Arc.ButtonVariant.Ghost;
        button.Padding = default;
        string description = $"{Name}，{Detail}，{State}";
        AutomationProperties.SetName(button, description);
        ToolTip.SetTip(button, description);
        return new Border
        {
            Background = Active ? Selected : Brushes.Transparent,
            BorderBrush = Active ? Teal : Highlight, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 0, 6), Child = new Grid { Children = { button, content } }
        };
    }
}
