using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Desktop.ViewModels;

namespace Netor.Sayinput.Desktop.Views;

public partial class SettingsBody : UserControl
{
    public SettingsBody()
    {
        InitializeComponent();
        DeviceBox.TextSelector = SettingLabels.DeviceText;
        DeviceBox.ValueSelector = SettingLabels.DeviceValue;
        SpeechBox.TextSelector = SettingLabels.ChoiceText;
        EngineBox.TextSelector = SettingLabels.ChoiceText;
        PolishEngineBox.TextSelector = SettingLabels.ChoiceText;
        MotionBox.TextSelector = SettingLabels.ChoiceText;

        // 模型下拉的项就是模型名本身，给一个取值器才能把 SelectedItem 绑回 Draft.OnlineModel。
        OnlineModelBox.TextSelector = SettingLabels.ModelText;
        OnlineModelBox.ValueSelector = SettingLabels.ModelText;
        PttCapture.ListenRequested += (_, _) =>
        {
            if (DataContext is ShellViewModel viewModel)
            {
                viewModel.Settings.ArmHotkeyCapture();
            }
        };

    }

    private void Mode_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel viewModel && sender is Control control && control.Tag is string text && int.TryParse(text, out var index))
        {
            viewModel.Settings.Draft.InputModeIndex = index;
        }
    }

    private void WorkMode_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel viewModel && sender is Control control && control.Tag is string text && int.TryParse(text, out var index))
        {
            viewModel.Settings.Draft.WorkModeIndex = index;
        }
    }

    private void Polish_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel viewModel && sender is Control control && control.Tag is string mode)
        {
            viewModel.Settings.Draft.PolishMode = mode;
        }
    }

    private void Permission_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel viewModel)
        {
            viewModel.Settings.OpenPermissionCommand.Execute(null);
        }
    }

    /// <summary>
    /// 从文件重新载入热词，丢弃编辑框里的未保存改动。
    /// 原来的「浏览」按钮会把 StaticFile 改成绝对路径，用户选到的往往是安装目录里的只读副本，
    /// 寻址也容易定位错目录；改成直接编辑后不再需要选文件，只保留“重新读一次”动作。
    /// </summary>
    private void ReloadTerms_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel viewModel)
        {
            _ = viewModel.Settings.ReloadStaticTermsAsync();
        }
    }
}
