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
public sealed partial class DesktopSession : IDisposable

{
    private readonly DesktopServices _host;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TrayIcon _tray;
    private OverlayWindow? _overlay;
    private PanelWindow? _panel;
    private bool _panelShown;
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
        // 面板不在这里 Show：Show 会把窗口直接映射到屏幕，而开头那一刻缓冲是空的，
        // 于是用户一启动就看到一个透明空面板，还盖住胶囊。改成首次真需要显示时再 Show（见 SyncPanel）。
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
        if (check is RuntimeCheckPassedEvent && Settings.Current.Asr.WarmupOnStart)
        {
            Ingress.TryPost(new WarmupRequestedEvent());
        }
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
        var dialog = new ConfirmWindow(ShellPages.QuitConfirm);
        var owner = PrimaryOwner();
        if (owner is null)
        {
            RequestQuit();
            return;
        }

        // 面板常显时悬浮窗是隐藏的，ShowDialog 的 owner 不可见会让对话框自己也不显示、
        // 或者被面板遮住，用户点「退出」后什么也没发生。所以 owner 取「当前真的在显示」的窗口。
        var accepted = await dialog.ShowDialog<bool?>(owner);
        if (accepted == true)
        {
            RequestQuit();
        }
    }

    /// <summary>当前可用的对话框宿主：优先可见的窗口，都不可见时退到悬浮窗。</summary>
    private Window? PrimaryOwner()
    {
        if (_main is { IsVisible: true } main)
        {
            return main;
        }

        if (_panel is { IsVisible: true } panel)
        {
            return panel;
        }

        return _overlay ?? (Window?)_panel;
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
        var owner = PrimaryOwner();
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
