using Avalonia;
using Avalonia.Controls;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Desktop.Shell;

namespace Netor.Sayinput.Desktop.Views;

/// <summary>供应商参数区容器。数据上下文由宿主页设为 <c>Settings.ProviderSettings</c>。</summary>
public partial class ProviderSettingsPanel : UserControl
{
    public static readonly StyledProperty<ShellChrome?> ChromeProperty =
        AvaloniaProperty.Register<ProviderSettingsPanel, ShellChrome?>(nameof(Chrome));

    public ProviderSettingsPanel()
    {
        InitializeComponent();
        ChromeProperty.Changed.AddClassHandler<ProviderSettingsPanel>((panel, _) => panel.PushChrome());
        DataContextChanged += (_, _) => PushChrome();
    }

    /// <summary>外壳配色。本区 DataContext 不是外壳，颜色由宿主传入。</summary>
    public ShellChrome? Chrome
    {
        get => GetValue(ChromeProperty);
        set => SetValue(ChromeProperty, value);
    }

    private void PushChrome()
    {
        if (DataContext is ProviderSettingsViewModel model && Chrome is { } chrome)
        {
            model.UseChrome(chrome);
        }
    }
}
