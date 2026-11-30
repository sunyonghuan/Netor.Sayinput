using Avalonia.Controls;
using Avalonia.Threading;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Shell;

public sealed partial class DesktopSession
{
    private TrayIcon BuildTray()
    {
        var menu = new NativeMenu();
        menu.Add(Item("设置", () => Shell.OpenMainCommand.Execute(null)));
        menu.Add(Item("切换输入模式", ToggleInputMode));
        menu.Add(Item("立即休眠", () => Shell.SleepCommand.Execute(null)));
        menu.Add(Item("暂停或开启播报", () => Shell.ToggleSpeechCommand.Execute(null)));
        menu.Add(Item("退出", () => Shell.QuitCommand.Execute(null)));
        var icon = new TrayIcon
        {
            Icon = TrayGlyph.Create(AppState.Sleeping, false),
            ToolTipText = Shell.StatusTip,
            Command = Shell.OpenMainCommand,
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) =>
        {
            icon.Icon = TrayGlyph.Create(Shell.Status, Shell.IsSpeaking);
            icon.ToolTipText = Shell.StatusTip;
        };
        timer.Start();

        // Avalonia 12 必须把 TrayIcon 挂到应用才创建原生托盘；否则图标不出现。
        if (Avalonia.Application.Current is not null)
        {
            TrayIcon.SetIcons(Avalonia.Application.Current, new TrayIcons { icon });
            icon.Menu = menu;
        }

        return icon;
    }


    private async void ToggleInputMode()
    {
        var current = Settings.Current;
        var next = current.InputMode == InputMode.PushToTalk ? InputMode.VoiceWake : InputMode.PushToTalk;
        try
        {
            await Settings.SaveAsync(current with { InputMode = next }, CancellationToken.None);
        }
        catch (Exception)
        {
            // 保存失败时不改变运行状态。
        }
    }

    private static NativeMenuItem Item(string header, Action action)
    {
        var item = new NativeMenuItem(header);
        item.Click += (_, _) => action();
        return item;
    }
}
