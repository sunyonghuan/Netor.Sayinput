using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.ViewModels;

namespace Netor.Sayinput.Desktop.Views;

/// <summary>
/// 悬浮胶囊窗口。一个正方形安全边界里画五层结构，圆环恒在窗口正中。
/// <para>
/// 位置：工作区水平居中、靠下方（原型里胶囊圆心在屏幕水平中线、靠屏幕下方）。
/// 尺寸：跟随「胶囊尺寸」设置等比缩放，DPR 变化时重算物理尺寸并保持水平居中。
/// </para>
/// <para>
/// 胶囊不再与面板互斥——面板从胶囊正上方长出来，两者同时可见。
/// </para>
/// </summary>
public partial class OverlayWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly TopmostKeeper _topmost = new();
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
            // X11：声明归属并（默认）跟随当前虚拟桌面。必须在 Opened（已 map）之后做，
            // 映射之前发的消息会被窗口管理器的接管流程覆盖掉。
            // Wayland 下该调用什么都不做，行为与以前一致。
            X11Workspace.Apply(this);
            _timer.Start();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            // 从跟随列表摘掉：窗口销毁后再读它的桌面号会一直报 BadWindow。
            X11Workspace.Detach(this);
        };
    }

    public event EventHandler? DragFinished;

    public event EventHandler<double>? FrameAdvanced;

    /// <summary>当帧的胶囊尺寸，供会话层计算面板底边距。</summary>
    public CapsuleMetrics Metrics => Capsule.Metrics;

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item(ShellPages.MenuSettings, vm => vm.OpenMainCommand));
        menu.Items.Add(Item(ShellPages.MenuSleep, vm => vm.SleepCommand));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(ShellPages.MenuQuit, vm => vm.QuitCommand));
        return menu;
    }


    /// <summary>胶囊控件本体（自绘）。供渲染验证与调试宿主直接推进动画。</summary>
    public Controls.CapsuleControl CapsuleView => Capsule;

    /// <summary>
    /// 把窗口改成指定边长，<b>不动位置</b>。
    /// <para>
    /// 供会话层在首次定位前使用：定位需要按最终尺寸算，而窗口此时还是 XAML 里的初值。
    /// 若先定位再由 <see cref="FitSize"/> 改尺寸，那一步会把“保持圆心不动”的补偿叠上去，
    /// 胶囊就整体偏了半个差值（实测偏 6px）。
    /// </para>
    /// </summary>
    public void ApplyLogicalSide(int side)
    {
        if (side <= 0)
        {
            return;
        }

        Width = side;
        Height = side;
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

    private void OnTick()
    {
        var stamp = Stopwatch.GetTimestamp();
        if (DataContext is ShellViewModel viewModel)
        {
            var seconds = (DateTime.UtcNow - _started).TotalSeconds;
            viewModel.Tick();
            var reduce = MotionPreference.Reduce(viewModel.Settings.Ui.ReduceMotion, viewModel.Settings.Draft.PanelFontPx);
            // 时间必须随状态一起进来：CapsuleControl.Apply 的第一个参数就是单调时钟。
            // 上一轮把「Advance(seconds)」这行删掉而忘了补，_now 恒为 0，
            // 待机动效、形态切换全停在第一帧，发送成功的 Done 也因 0 < _doneUntil 而永不退场。
            Capsule.Apply(
                seconds,
                viewModel.Status,
                viewModel.IsSpeaking,
                viewModel.OutputCopied,
                viewModel.HasOverlayWarning,
                viewModel.Settings.Draft.OverlaySizePx,
                viewModel.Motion.NodToken,
                viewModel.Motion.ShakeToken,
                reduce,
                viewModel.IsVoiceAwake,
                viewModel.HasFinalText,
                viewModel.IsAssistantCallActive);
            FitSize();
            // 胶囊是设置与退出的唯一可信入口，因此只跟悬浮界面开关走。
            // 面板现在长在它上方，不再抢占它的位置，两者可以同时可见。
            IsVisible = PanelVisibility.ShouldShowCapsule(viewModel.Settings.Draft.OverlayEnabled);
            // 与面板同一理由：Topmost 只在设置那一刻生效，同层窗口会把胶囊压下去。
            // 胶囊是设置与退出的唯一可信入口，被盖住等于功能消失，所以也定期重申（仅 Windows 有实际动作）。
            if (IsVisible && _topmost.TryTake(seconds))
            {
                WindowChrome.EnsureTopmost(this);
            }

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

    /// <summary>
    /// 胶囊窗口是正方形安全边界，宽高一起跟随「胶囊尺寸」设置。
    /// <para>
    /// 尺寸变化时保持圆心不动：只改宽高会让窗口以左上角为锚点变化，
    /// 圆环就跟着往右下挪半个增量，看起来像胶囊在漂移。这里按增量把原点补偿一半，
    /// 于是放大缩小时圆心始终停在原处，面板的底边距也不必重算偏移。
    /// </para>
    /// </summary>
    private void FitSize()
    {
        if (_dragging)
        {
            return;
        }

        var logical = Capsule.BoxSide;
        if (logical <= 0)
        {
            return;
        }

        var currentWidth = Logical(Width, logical);
        var currentHeight = Logical(Height, logical);
        if (currentWidth == logical && currentHeight == logical)
        {
            return;
        }

        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        var scale = screen?.Scaling ?? 1;
        var dx = OverlayGeometry.Physical((logical - currentWidth) / 2, scale);
        var dy = OverlayGeometry.Physical((logical - currentHeight) / 2, scale);
        Position = new PixelPoint(Position.X - dx, Position.Y - dy);
        Width = logical;
        Height = logical;
    }

    private static int Logical(double value, int fallback) =>
        double.IsNaN(value) || double.IsInfinity(value) || value <= 0 ? fallback : (int)Math.Round(value);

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
