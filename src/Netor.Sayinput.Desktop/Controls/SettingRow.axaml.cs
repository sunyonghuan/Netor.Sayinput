using Avalonia;
using Avalonia.Controls;

namespace Netor.Sayinput.Desktop.Controls;

public partial class SettingRow : UserControl
{
    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<SettingRow, string>(nameof(Title), "");

    public static readonly StyledProperty<string> HintProperty =
        AvaloniaProperty.Register<SettingRow, string>(nameof(Hint), "");

    public static readonly StyledProperty<string> KeyProperty =
        AvaloniaProperty.Register<SettingRow, string>(nameof(Key), "");

    public static readonly StyledProperty<object?> AccessoryProperty =
        AvaloniaProperty.Register<SettingRow, object?>(nameof(Accessory));
    public SettingRow()
    {
        InitializeComponent();
    }

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Hint
    {
        get => GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }

    public string Key
    {
        get => GetValue(KeyProperty);
        set => SetValue(KeyProperty, value);
    }

    public object? Accessory
    {
        get => GetValue(AccessoryProperty);
        set => SetValue(AccessoryProperty, value);
    }
}
