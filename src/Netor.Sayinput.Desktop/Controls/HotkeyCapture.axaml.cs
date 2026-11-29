using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Netor.Sayinput.Desktop.Settings;
using TKCode.Arc;


namespace Netor.Sayinput.Desktop.Controls;

/// <summary>点击后把录键交给全局监听。没有监听方时，自己记下最多 5 个键。</summary>
public partial class HotkeyCapture : UserControl
{
    private readonly HashSet<Key> _held = [];
    private readonly List<Key> _order = [];

    public static readonly StyledProperty<string?> KeysTextProperty =
        AvaloniaProperty.Register<HotkeyCapture, string?>(nameof(KeysText), "left windows + left alt");

    public string? KeysText
    {
        get => GetValue(KeysTextProperty);
        set => SetValue(KeysTextProperty, value);
    }

    public event EventHandler? ListenRequested;

    public HotkeyCapture()
    {
        InitializeComponent();
        KeysTextProperty.Changed.AddClassHandler<HotkeyCapture>((sender, _) => sender.RefreshLabel());
        Loaded += (_, _) => RefreshLabel();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ShellPalette.Changed += OnPalette;
        RefreshLabel();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ShellPalette.Changed -= OnPalette;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (ListenRequested is null)
        {
            return;
        }

        ListenRequested.Invoke(this, EventArgs.Empty);
        ShowChips(["请按下"]);
        Frame.BorderBrush = ShellPalette.Brush(ShellPalette.Brand);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (ListenRequested is not null)
        {
            return;
        }

        e.Handled = true;
        if (e.Key is Key.Escape or Key.None or Key.System)
        {
            _held.Clear();
            _order.Clear();
            return;
        }

        if (_held.Add(e.Key) && _order.Count < 5)
        {
            _order.Add(e.Key);
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (ListenRequested is not null)
        {
            return;
        }

        e.Handled = true;
        _held.Remove(e.Key);
        if (_held.Count > 0 || _order.Count == 0)
        {
            return;
        }

        var names = _order.Select(Map).Where(static name => name is not null).Cast<string>().ToArray();
        _order.Clear();
        if (names.Length == 0)
        {
            return;
        }

        KeysText = string.Join(" + ", names);
    }

    private void OnPalette() => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshLabel);

    private void RefreshLabel()
    {
        if (string.IsNullOrWhiteSpace(KeysText))
        {
            ShowChips(["点击后按下"]);
            return;
        }

        ShowChips(KeysText.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(SettingLabels.Hotkey)
            .ToArray());
    }

    private void ShowChips(IReadOnlyList<string> labels)
    {
        Chips.Children.Clear();
        var background = ShellPalette.Brush(ShellPalette.Kbd);
        var border = ShellPalette.Brush(ShellPalette.LineStrong);
        var ink = ShellPalette.Brush(ShellPalette.Ink);
        foreach (var label in labels)
        {
            Chips.Children.Add(new Border
            {
                Background = background,
                BorderBrush = border,
                BorderThickness = new Thickness(1, 1, 1, 2),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 3),
                Child = new TextBlock { Text = label, FontSize = 11, Foreground = ink },
            });
        }

        Frame.Background = ShellPalette.Brush(ShellPalette.Surface);
        Frame.BorderBrush = ShellPalette.Brush(IsFocused ? ShellPalette.Brand : ShellPalette.LineStrong);
        if (Frame.Child is ArcGlyph glyph)
        {
            glyph.Foreground = ink;
        }
    }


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
