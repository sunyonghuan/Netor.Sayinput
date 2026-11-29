using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TKCode.Arc;


namespace Netor.Sayinput.Desktop.Controls;

/// <summary>原型里的导航项和胶囊选项。不用 Arc 按钮，避免默认黑底。</summary>
public class ChoiceChip : ContentControl
{
    public static readonly StyledProperty<bool> IsChosenProperty =
        AvaloniaProperty.Register<ChoiceChip, bool>(nameof(IsChosen));

    public static readonly StyledProperty<string> KindProperty =
        AvaloniaProperty.Register<ChoiceChip, string>(nameof(Kind), "nav");

    private Border? _frame;

    public ChoiceChip()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        HorizontalAlignment = HorizontalAlignment.Stretch;
        IsChosenProperty.Changed.AddClassHandler<ChoiceChip>((chip, _) => chip.Repaint());
        KindProperty.Changed.AddClassHandler<ChoiceChip>((chip, _) => chip.Repaint());
    }

    public event EventHandler<RoutedEventArgs>? Click;

    public bool IsChosen
    {
        get => GetValue(IsChosenProperty);
        set => SetValue(IsChosenProperty, value);
    }

    public string Kind
    {
        get => GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _frame = e.NameScope.Find<Border>("Frame");
        Repaint();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShellPalette.Changed += OnPalette;
        Repaint();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ShellPalette.Changed -= OnPalette;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.InitialPressMouseButton == MouseButton.Left)
        {
            Click?.Invoke(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Enter or Key.Space)
        {
            Click?.Invoke(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void OnPalette() => Avalonia.Threading.Dispatcher.UIThread.Post(Repaint);

    private void Repaint()
    {
        var mode = string.Equals(Kind, "mode", StringComparison.Ordinal);
        CornerRadius = new CornerRadius(mode ? 999 : 10);
        Padding = mode ? new Thickness(14, 6) : new Thickness(12, 9);
        FontSize = 13;
        FontWeight = IsChosen ? Avalonia.Media.FontWeight.SemiBold : Avalonia.Media.FontWeight.Normal;
        Background = ShellPalette.Brush(IsChosen ? (mode ? ShellPalette.BrandSoft : ShellPalette.Surface) : (mode ? ShellPalette.Surface : Colors.Transparent));
        Foreground = ShellPalette.Brush(IsChosen ? ShellPalette.BrandText : ShellPalette.Muted);
        BorderBrush = ShellPalette.Brush(IsChosen ? (mode ? ShellPalette.Brand : ShellPalette.Line) : (mode ? ShellPalette.LineStrong : Colors.Transparent));
        BorderThickness = new Thickness(mode || IsChosen ? 1 : 0);
        if (_frame is not null)
        {
            _frame.Background = Background;
            _frame.BorderBrush = BorderBrush;
            _frame.BorderThickness = BorderThickness;
            _frame.CornerRadius = CornerRadius;
            _frame.Padding = Padding;
        }
        if (Content is Control root)
        {
            PaintContent(root);
        }

    }

    private void PaintContent(Control control)
    {
        switch (control)
        {
            case TextBlock text:
                text.Foreground = Foreground;
                break;
            case ArcGlyph glyph:
                glyph.Foreground = Foreground;
                break;
        }

        if (control is not Panel panel)
        {
            return;
        }

        foreach (var child in panel.Children)
        {
            if (child is Control nested)
            {
                PaintContent(nested);
            }
        }
    }


    static ChoiceChip()
    {
        TemplateProperty.OverrideDefaultValue<ChoiceChip>(new FuncControlTemplate<ChoiceChip>((chip, scope) =>
        {
            var frame = new Border { Name = "Frame" };
            var content = new ContentPresenter
            {
                Name = "PART_ContentPresenter",
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Left,
                [!ContentPresenter.ContentProperty] = chip[!ContentProperty],
                [!ContentPresenter.ContentTemplateProperty] = chip[!ContentTemplateProperty],
                [!ContentPresenter.ForegroundProperty] = chip[!ForegroundProperty],
            };
            frame.Child = content;
            scope.Register("Frame", frame);
            scope.Register("PART_ContentPresenter", content);
            return frame;
        }));
    }
}
