using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
namespace Netor.Sayinput.Desktop.Controls;

/// <summary>原型右侧窄数字框。</summary>
public class NumberBox : TextBox
{
    public static readonly StyledProperty<double> NumberProperty =
        AvaloniaProperty.Register<NumberBox, double>(nameof(Number), defaultBindingMode: BindingMode.TwoWay);

    private bool _editing;

    public NumberBox()
    {
        Width = 88;
        MinHeight = 32;
        MaxHeight = 32;
        FontFamily = new FontFamily("Consolas");
        FontSize = 13;
        Padding = new Thickness(8, 4);
        CornerRadius = new CornerRadius(6);
        BorderThickness = new Thickness(1);
        NumberProperty.Changed.AddClassHandler<NumberBox>((box, _) => box.Show());
        LostFocus += (_, _) => Commit();
        GotFocus += (_, _) => _editing = true;
    }

    public double Number
    {
        get => GetValue(NumberProperty);
        set => SetValue(NumberProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShellPalette.Changed += OnPalette;
        Paint();
        Show();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ShellPalette.Changed -= OnPalette;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnPalette() => Avalonia.Threading.Dispatcher.UIThread.Post(Paint);

    private void Paint()
    {
        Background = ShellPalette.Brush(ShellPalette.Surface);
        Foreground = ShellPalette.Brush(ShellPalette.Ink);
        BorderBrush = ShellPalette.Brush(ShellPalette.LineStrong);
    }

    private void Show()
    {
        if (_editing && IsFocused)
        {
            return;
        }

        Text = Number.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
    }

    private void Commit()
    {
        _editing = false;
        if (double.TryParse(Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value))
        {
            Number = value;
        }

        Show();
    }
}
