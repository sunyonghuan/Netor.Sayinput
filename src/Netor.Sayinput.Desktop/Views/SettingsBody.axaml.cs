using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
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
        BackendBox.TextSelector = SettingLabels.ChoiceText;
        EngineBox.TextSelector = SettingLabels.ChoiceText;
        MotionBox.TextSelector = SettingLabels.ChoiceText;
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

    private async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellViewModel viewModel)
        {
            return;
        }

        var top = TopLevel.GetTopLevel(this);
        if (top is null)
        {
            return;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            Title = "选择术语表",
        });
        if (files.Count == 0)
        {
            return;
        }

        var local = files[0].TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(local))
        {
            viewModel.Settings.Draft.StaticFile = local;
        }
    }
}
