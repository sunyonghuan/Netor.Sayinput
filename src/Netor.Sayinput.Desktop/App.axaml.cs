using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Netor.Sayinput.Desktop.Composition;
using Netor.Sayinput.Desktop.Shell;
using TKCode.Arc;


namespace Netor.Sayinput.Desktop;

public partial class App : Avalonia.Application
{
    private DesktopSession? _session;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // 此刻 UI 线程调度器已就绪，可以补发那些「启动早于 UI」的界面回调。
        // 不补发等于设置页的显卡型号一直停在加载中；而让它们在没有调度器时直接 Post，
        // 会把 Dispatcher 绑到后台线程，主线程再初始化就进程退出（详见 UiDispatch）。
        UiStartup.FlushPending(Program.Services);

        var dark = ArcTheme.Manager.IsDark;
        ThemeAppearance.SyncFluent(dark);
        Program.Host.Shell.NoteTheme(dark);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _session = new DesktopSession(Program.Host);
            if (!_session.Start())
            {
                desktop.Shutdown(0);
                return;
            }

            desktop.ShutdownRequested += (_, _) => _session.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
