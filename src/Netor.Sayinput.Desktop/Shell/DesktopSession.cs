using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Netor.Sayinput.Desktop.Composition;
using Netor.Sayinput.Desktop.Dialogs;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Desktop.Views;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;
using Netor.Sayinput.Infrastructure.Platform.Shell;
using Netor.Sayinput.Infrastructure.Platform.Update;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>桌面会话：单实例、悬浮窗、托盘、首次引导和退出确认。</summary>
public sealed class DesktopSession : IDisposable
{
    private readonly DesktopServices _host;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TrayIcon _tray;
    private OverlayWindow? _overlay;
    private PanelWindow? _panel;
    private MainWindow? _main;
    private bool _quitPosted;

    public DesktopSession(DesktopServices host)
    {
        _host = host;
        Shell = host.Shell;
        Settings = host.Settings;
        Ingress = host.Ingress;
        Lock = host.SingleInstance;
        Runtime = host.Runtime;
        _tray = BuildTray();
    }

    public ShellViewModel Shell { get; }

    public IAppSettings Settings { get; }

    public IPipelineEventIngress Ingress { get; }

    public SingleInstanceLock Lock { get; }

    public Composition.SessionRuntime Runtime { get; }

    public bool Start()
    {
        if (!Lock.TryAcquire())
        {
            return false;
        }

        _host.Directories.EnsureInitialized();
        AlignAutostart();
        _overlay = new OverlayWindow { DataContext = Shell };
        _panel = new PanelWindow { DataContext = Shell };
        PlaceOverlay();
        _overlay.DragFinished += (_, _) =>
        {
            RememberOverlay();
            _panel?.ClearCustomPosition();
        };
        _overlay.FrameAdvanced += (_, seconds) => SyncPanel(seconds);
        Shell.OpenMainRequested += (_, _) => ShowMain();
        Shell.QuitRequested += (_, _) => _ = ConfirmQuitAsync();
        _overlay.Show();
        _panel.Show();
        _tray.IsVisible = true;
        var launch = LaunchCounter.Begin(_host.UserDataDirectory);
        if (launch.ShowGuide)
        {
            Shell.FirstRun.Open();
        }

        if (launch.OpenMain)
        {
            ShowMain();
        }

        Ingress.TryPost(new AppStartedEvent());
        var probe = _host.Probe;
        var check = RuntimeProbe.Check(probe, Settings.Current);
        Ingress.TryPost(check);
        _host.Updater.MarkHealthy();
        _ = RunSessionAsync();
        if (check is RuntimeCheckFailedEvent failed)
        {
            RuntimeNoticeWindow.Show(failed.Missing);
        }

        _ = OfferUpdateAsync();
        return true;
    }
    private void AlignAutostart()
    {
        if (!Settings.Current.Autostart)
        {
            return;
        }

        var autostart = _host.Autostart;
        var viewModel = _host.SettingsView;
        _ = Task.Run(() =>
        {
            try
            {
                var result = autostart.Apply(true);
                if (!result.Succeeded)
                {
                    Dispatcher.UIThread.Post(() => viewModel.ShowAutostartFailure(result.FailureReason));
                }
            }
            catch (Exception)
            {
                // 启动对齐失败不阻止会话。设置页保存时会再提示。
            }
        });
    }


    public void ShowMain()
    {
        if (_main is null)
        {
            _main = new MainWindow { DataContext = Shell };
            _main.Closing += (_, _) => _main = null;
        }

        _main.Show();
        _main.Activate();
    }

    private async Task ConfirmQuitAsync()
    {
        var dialog = new ConfirmWindow("\u9000\u51fa\u540e\u4f1a\u505c\u6b62\u542c\u5199\u3002\u786e\u8ba4\u9000\u51fa\uff1f");
        Window? owner = _main ?? (Window?)_overlay;
        if (owner is null)
        {
            RequestQuit();
            return;
        }

        var accepted = await dialog.ShowDialog<bool?>(owner);
        if (accepted == true)
        {
            RequestQuit();
        }
    }

    private void RequestQuit()
    {
        if (_quitPosted)
        {
            return;
        }

        _quitPosted = true;
        Ingress.TryPost(new QuitRequestedEvent(false));
        _lifetime.Cancel();
        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }

    private async Task RunSessionAsync()
    {
        try
        {
            await Runtime.RunAsync(_lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            await Dispatcher.UIThread.InvokeAsync(Shell.Tick);
        }
    }

    private void PlaceOverlay()
    {
        if (_overlay is null)
        {
            return;
        }

        var screen = _overlay.Screens.Primary ?? _overlay.Screens.All.FirstOrDefault();
        if (screen is null)
        {
            return;
        }

        _overlay.Position = OverlayPlacement.Resolve(
            screen,
            Settings.Current.Ui.OverlayOffset,
            (int)Math.Round(_overlay.Width),
            (int)Math.Round(_overlay.Height));
    }

    private void SyncPanel(double seconds)
    {
        if (_panel is null || _overlay is null)
        {
            return;
        }

        var reduce = MotionPreference.Reduce(Settings.Current.Ui.ReduceMotion, Shell.Settings.Draft.PanelFontPx);
        Shell.Chrome.Apply(Shell.IsDark, Settings.Current.Ui);
        _panel.Advance(Shell, reduce, seconds);
        if (_panel.HasCustomPosition || _panel.IsDragging || !_panel.IsVisible)
        {
            return;
        }

        var screen = _overlay.Screens.ScreenFromWindow(_overlay) ?? _overlay.Screens.Primary;
        if (screen is null || _panel.Bounds.Width < 1 || _overlay.Bounds.Width < 1)
        {
            return;
        }

        var area = screen.WorkingArea;
        var span = new PixelSpan(area.X, area.Y, area.Right, area.Bottom);
        var scale = screen.Scaling;
        var place = PanelGeometry.Place(
            span,
            _overlay.Position.X,
            _overlay.Position.Y,
            OverlayGeometry.Physical((int)Math.Round(_overlay.Bounds.Width), scale),
            OverlayGeometry.Physical((int)Math.Round(_overlay.Bounds.Height), scale),
            OverlayGeometry.Physical((int)Math.Round(_panel.Bounds.Width), scale),
            OverlayGeometry.Physical((int)Math.Round(_panel.Bounds.Height), scale),
            scale);
        _panel.Position = new PixelPoint(place.X, place.Y);
    }

    private void RememberOverlay()
    {
        if (_overlay is null)
        {
            return;
        }

        var screen = _overlay.Screens.ScreenFromWindow(_overlay) ?? _overlay.Screens.Primary;
        if (screen is null)
        {
            return;
        }

        var offset = OverlayPlacement.Format(
            screen,
            _overlay.Position,
            (int)_overlay.Bounds.Width,
            (int)_overlay.Bounds.Height);
        _ = Settings.SaveAsync(OverlayPlacement.WithOffset(Settings.Current, offset), CancellationToken.None);
    }

    private TrayIcon BuildTray()
    {
        var menu = new NativeMenu();
        menu.Add(Item("打开主界面", () => Shell.OpenMainCommand.Execute(null)));
        menu.Add(Item("切换输入模式", ToggleInputMode));
        menu.Add(Item("立即休眠", () => Shell.SleepCommand.Execute(null)));
        menu.Add(Item("暂停或开启播报", () => Shell.ToggleSpeechCommand.Execute(null)));
        menu.Add(Item("退出", () => Shell.QuitCommand.Execute(null)));
        var icon = new TrayIcon
        {
            Icon = TrayGlyph.Create(AppState.Sleeping, false),
            ToolTipText = Shell.StatusTip,
            Menu = menu,
            Command = Shell.OpenMainCommand,
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) =>
        {
            icon.Icon = TrayGlyph.Create(Shell.Status, Shell.IsSpeaking);
            icon.ToolTipText = Shell.StatusTip;
        };
        timer.Start();
        return icon;
    }

    private void ToggleInputMode()
    {
        var current = Settings.Current;
        var next = current.InputMode == InputMode.PushToTalk ? InputMode.VoiceWake : InputMode.PushToTalk;
        _ = Settings.SaveAsync(current with { InputMode = next }, CancellationToken.None);
    }

    private static NativeMenuItem Item(string header, Action action)
    {
        var item = new NativeMenuItem(header);
        item.Click += (_, _) => action();
        return item;
    }

    private async Task OfferUpdateAsync()
    {
        var updater = _host.Updater;
        try
        {
            if (!updater.HasPending)
            {
                var check = await updater.CheckAsync(_lifetime.Token).ConfigureAwait(true);
                if (check.Status != UpdateCheckStatus.Available || check.Offer is null)
                {
                    return;
                }

                var downloaded = await updater.DownloadAsync(check.Offer, _lifetime.Token).ConfigureAwait(true);
                if (!downloaded.Succeeded)
                {
                    await ShowNoticeAsync("更新没有下载成功：" + downloaded.Detail).ConfigureAwait(true);
                    return;
                }
            }

            if (await ConfirmAsync("新版本已下载。现在重启并安装？").ConfigureAwait(true))
            {
                RestartForUpdate();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            // 更新失败不阻止本次使用。
        }
    }

    private void RestartForUpdate()
    {
        if (!UpdateProcess.TryStart(Environment.ProcessPath, "--apply-update " + Environment.ProcessId, out _))
        {
            _ = ShowNoticeAsync("无法启动安装进程。可以稍后再次打开程序。");
            return;
        }

        RequestQuit();
    }

    private Task ShowNoticeAsync(string message) => ConfirmAsync(message);

    private Task<bool> ConfirmAsync(string message)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            return ConfirmCoreAsync(message);
        }

        var source = new TaskCompletionSource<bool>();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                source.TrySetResult(await ConfirmCoreAsync(message).ConfigureAwait(true));
            }
            catch (Exception ex)
            {
                source.TrySetException(ex);
            }
        });
        return source.Task;
    }

    private async Task<bool> ConfirmCoreAsync(string message)
    {
        var owner = _main ?? (Window?)_overlay;
        if (owner is null)
        {
            return false;
        }

        var dialog = new ConfirmWindow(message);
        return await dialog.ShowDialog<bool?>(owner).ConfigureAwait(true) == true;
    }




    public void Dispose()
    {
        _lifetime.Cancel();
        _tray.Dispose();
        _lifetime.Dispose();
    }
}
