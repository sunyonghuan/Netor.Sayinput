using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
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
        var title = Plain(Name);
        var detail = Label(string.IsNullOrEmpty(Detail) ? " " : Detail, 11);
        title.MaxLines = detail.MaxLines = 1;
        title.TextTrimming = detail.TextTrimming = TextTrimming.CharacterEllipsis;
        var text = Stack(title, detail);
        text.Spacing = 1;
        text.VerticalAlignment = VerticalAlignment.Center;
        var content = Columns("48,*", new WardrobeThumbnail(Parts), text);
        content.IsHitTestVisible = false;
        content.Margin = new Thickness(8, 6);
        var row = new Border
        {
            Background = Active ? Selected : Brushes.Transparent,
            BorderBrush = Active ? Teal : Highlight,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Margin = new Thickness(0, 0, 0, 6),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = content
        };
        row.PointerEntered += (_, _) =>
        {
            if (!Active) row.Background = Highlight;
        };
        row.PointerExited += (_, _) => row.Background = Active ? Selected : Brushes.Transparent;
        row.PointerPressed += (_, e) =>
        {
            Choose();
            e.Handled = true;
        };
        AutomationProperties.SetName(row, Name);
        ToolTip.SetTip(row, Name);
        return row;
    }
}
