using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;

namespace Netor.Sayinput.Desktop.Controls;

/// <summary>原型滑条：品牌色已选段、深色剩余段、白圆点。</summary>
public class BrandSlider : Control
{
    public static readonly StyledProperty<double> MinimumProperty =
        AvaloniaProperty.Register<BrandSlider, double>(nameof(Minimum));

    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<BrandSlider, double>(nameof(Maximum), 100);

    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<BrandSlider, double>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> SmallChangeProperty =
        AvaloniaProperty.Register<BrandSlider, double>(nameof(SmallChange));

    public BrandSlider()
    {
        Width = 150;
        Height = 22;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    static BrandSlider()
    {
        AffectsRender<BrandSlider>(ValueProperty, MinimumProperty, MaximumProperty);
    }

    public double Minimum
    {
        get => GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double SmallChange
    {
        get => GetValue(SmallChangeProperty);
        set => SetValue(SmallChangeProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var y = Bounds.Height / 2;
        var track = new Rect(7, y - 2, Math.Max(0, Bounds.Width - 14), 4);
        context.DrawRectangle(ShellPalette.Brush(ShellPalette.Track), null, new RoundedRect(track, 2));
        var span = Math.Max(0.0001, Maximum - Minimum);
        var t = Math.Clamp((Value - Minimum) / span, 0, 1);
        context.DrawRectangle(ShellPalette.Brush(ShellPalette.Brand), null, new RoundedRect(new Rect(track.X, track.Y, track.Width * t, track.Height), 2));
        var center = new Point(track.X + (track.Width * t), y);
        context.DrawEllipse(Brushes.White, new Pen(ShellPalette.Brush(ShellPalette.Brand), 2), center, 7, 7);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        e.Pointer.Capture(this);
        Move(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer.Captured == this)
        {
            Move(e.GetPosition(this).X);
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer.Captured == this)
        {
            e.Pointer.Capture(null);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShellPalette.Changed += OnPalette;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ShellPalette.Changed -= OnPalette;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnPalette() => Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateVisual);

    private void Move(double x)
    {
        var width = Math.Max(1, Bounds.Width - 14);
        var t = Math.Clamp((x - 7) / width, 0, 1);
        var value = Minimum + (t * (Maximum - Minimum));
        if (SmallChange > 0)
        {
            value = Math.Round(value / SmallChange) * SmallChange;
        }

        Value = Math.Clamp(value, Minimum, Maximum);
    }
}
