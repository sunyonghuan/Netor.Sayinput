using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.ViewModels;

namespace Netor.Sayinput.Desktop.Views;

public partial class OverlayWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly DateTime _started = DateTime.UtcNow;
    private FrameCadence _pace = FrameCadence.Full;
    private bool _dragging;


    public OverlayWindow()
    {
        InitializeComponent();
        AppIcon.Apply(this);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => OnTick();
        // 胶囊右键菜单：Linux 上没有可靠的托盘服务时，它是唯一能主动打开设置、退出的入口。
        // 左键拖动仍用于移动位置，右键不参与拖动，所以不冲突。
        ContextMenu = BuildMenu();
        Opened += (_, _) =>
        {
            WindowChrome.ApplyFloating(this);
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item(ShellPages.MenuSettings, vm => vm.OpenMainCommand));
        menu.Items.Add(Item(ShellPages.MenuSleep, vm => vm.SleepCommand));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(ShellPages.MenuQuit, vm => vm.QuitCommand));
        return menu;
    }

    /// <summary>
    /// ContextMenu 不在逻辑树上，拿不到窗口的 DataContext，所以点击时从窗口现取。
    /// 不保存 ShellViewModel 引用：主窗口可能重建，ViewModel 也可能被替换。
    /// </summary>
    private MenuItem Item(string header, Func<ShellViewModel, RelayCommand> command)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) =>
        {
            if (DataContext is ShellViewModel viewModel)
            {
                command(viewModel).Execute(null);
            }
        };
        return item;
    }

    public event EventHandler? DragFinished;

    public event EventHandler<double>? FrameAdvanced;

    private void OnTick()
    {
        var stamp = Stopwatch.GetTimestamp();
        if (DataContext is ShellViewModel viewModel)
        {
            var seconds = (DateTime.UtcNow - _started).TotalSeconds;
            viewModel.Tick();
            var reduce = MotionPreference.Reduce(viewModel.Settings.Ui.ReduceMotion, viewModel.Settings.Draft.PanelFontPx);
            Capsule.Apply(viewModel, reduce);
            Capsule.Advance(seconds);
            // 胶囊与面板互斥，但只按「面板真的在显示」判定。以前用 HasPanelContent（含 IsCapturing），
            // 语音唤醒常驻 Listening 时胶囊被永久顶掉，而胶囊是打开设置与退出的唯一可信入口。
            IsVisible = PanelVisibility.ShouldShowCapsule(viewModel.Settings.Draft.OverlayEnabled, viewModel.IsPanelVisible);
            FitWidth();
            FrameAdvanced?.Invoke(this, seconds);
        }

        var frameMs = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
        _pace = _pace.Advance(Accessibility.RemoteSession, frameMs);
        var next = TimeSpan.FromMilliseconds(_pace.IntervalMs);
        if (_timer.Interval != next)
        {
            _timer.Interval = next;
        }
    }

    private void FitWidth()
    {
        if (_dragging)
        {
            return;
        }


        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        var scale = screen?.Scaling ?? 1;
        var logical = Math.Clamp(Capsule.CurrentWidth, 48, 220);
        var next = OverlayGeometry.Physical((int)Math.Round(logical), scale);
        var current = OverlayGeometry.Physical((int)Math.Round(Width), scale);
        if (next == current || next <= 0)
        {
            return;
        }

        Position = new PixelPoint(Position.X - (next - current), Position.Y);
        Width = logical;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var before = Position;
        _dragging = true;
        try
        {
            BeginMoveDrag(e);
        }
        finally
        {
            _dragging = false;
        }

        var after = Position;
        var moved = Math.Abs(after.X - before.X) + Math.Abs(after.Y - before.Y) >= 4;
        if (moved)
        {
            DragFinished?.Invoke(this, EventArgs.Empty);
        }
    }
}
