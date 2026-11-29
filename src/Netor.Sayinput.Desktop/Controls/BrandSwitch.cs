using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;

namespace Netor.Sayinput.Desktop.Controls;

/// <summary>原型开关：40×22，开启为品牌色。</summary>
public class BrandSwitch : ToggleButton
{
    private Border? _track;
    private Border? _thumb;

    public BrandSwitch()
    {
        Width = 40;
        Height = 22;
        Theme = null;
        ShellPalette.Changed += OnPalette;
    }

    static BrandSwitch()
    {
        TemplateProperty.OverrideDefaultValue<BrandSwitch>(new FuncControlTemplate<BrandSwitch>((_, scope) =>
        {
            var track = new Border
            {
                Name = "Track",
                CornerRadius = new CornerRadius(11),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            var thumb = new Border
            {
                Name = "Thumb",
                Width = 16,
                Height = 16,
                CornerRadius = new CornerRadius(8),
                Background = Avalonia.Media.Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(3, 0, 0, 0),
            };
            track.Child = thumb;
            scope.Register("Track", track);
            scope.Register("Thumb", thumb);
            return track;
        }));
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _track = e.NameScope.Find<Border>("Track");
        _thumb = e.NameScope.Find<Border>("Thumb");
        Paint();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsCheckedProperty)
        {
            Paint();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ShellPalette.Changed -= OnPalette;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnPalette() => Avalonia.Threading.Dispatcher.UIThread.Post(Paint);

    private void Paint()
    {
        if (_track is null || _thumb is null)
        {
            return;
        }

        _track.Background = ShellPalette.Brush(IsChecked == true ? ShellPalette.Brand : ShellPalette.LineStrong);
        _thumb.Margin = IsChecked == true ? new Thickness(21, 0, 0, 0) : new Thickness(3, 0, 0, 0);
    }
}
