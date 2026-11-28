using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Netor.Sayinput.Desktop.Controls;

/// <summary>记录最多 5 个键，包括只有修饰键的组合。</summary>
public partial class HotkeyCapture : UserControl
{
    private readonly HashSet<Key> _held = [];

    public static readonly StyledProperty<string?> KeysTextProperty =
        AvaloniaProperty.Register<HotkeyCapture, string?>(nameof(KeysText), "left windows + left alt");

    public string? KeysText
    {
        get => GetValue(KeysTextProperty);
        set => SetValue(KeysTextProperty, value);
    }

    public HotkeyCapture()
    {
        InitializeComponent();
        KeysTextProperty.Changed.AddClassHandler<HotkeyCapture>((sender, _) => sender.RefreshLabel());
        Loaded += (_, _) => RefreshLabel();
        GotFocus += (_, _) =>
        {
            Frame.BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#111111"));
            Frame.BorderThickness = new Thickness(2);
        };
        LostFocus += (_, _) =>
        {
            Frame.BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#33000000"));
            Frame.BorderThickness = new Thickness(1);
            Commit();
        };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            _held.Clear();
            return;
        }

        _held.Add(e.Key);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        e.Handled = true;
        Commit();
        _held.Remove(e.Key);
    }

    private void Commit()
    {
        if (_held.Count == 0)
        {
            return;
        }

        var names = _held.Take(5).Select(Map).Where(static name => name is not null).Cast<string>().ToArray();
        if (names.Length == 0)
        {
            return;
        }

        KeysText = string.Join(" + ", names);
        RefreshLabel();
    }

    private void RefreshLabel() => Label.Text = string.IsNullOrWhiteSpace(KeysText) ? "\u70b9\u51fb\u540e\u6309\u4e0b\u70ed\u952e" : KeysText;

    private static string? Map(Key key) => key switch
    {
        Key.LWin => "left windows",
        Key.RWin => "right windows",
        Key.LeftAlt => "left alt",
        Key.RightAlt => "right alt",
        Key.LeftCtrl => "left ctrl",
        Key.RightCtrl => "right ctrl",
        Key.LeftShift => "left shift",
        Key.RightShift => "right shift",
        Key.Escape or Key.None or Key.System => null,
        _ => key.ToString().ToLowerInvariant(),
    };
}
