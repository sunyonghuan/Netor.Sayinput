using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Netor.Sayinput.Desktop.Controls;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.ViewModels;

namespace Netor.Sayinput.Desktop.Views;

/// <summary>
/// 玻璃面板窗口。玻璃居中于胶囊圆心正上方，底部动作区按原型
/// <c>docs/界面原型/胶囊与面板动效.html</c> 的节奏弹出：按钮先级联出现，横隔条再从左侧画开。
/// <para>
/// 窗口自己不做定位计算：位置由 <see cref="DesktopSession"/> 每帧按
/// <see cref="PanelGeometry"/> 给出，因为定位需要同时知道胶囊窗口的坐标与 DPI，
/// 那些信息只有会话层持有。窗口只负责「画成什么样」。
/// </para>
/// <para>
/// 尺寸交给 <c>SizeToContent</c>：玻璃宽随文字增长，到 320 后换行撑高。
/// 因此窗口大小每帧都可能变，定位必须用当帧的 <see cref="GlassSize"/> 与 <see cref="Bounds"/>。
/// </para>
/// </summary>
public partial class PanelWindow : Window
{
    private readonly ScaleTransform _glassScale = new();
    private readonly TopmostKeeper _topmost = new();
    private readonly TranslateTransform _glassShift = new();
    private readonly ScaleTransform _dividerScale = new(0.5, 1);
    private readonly ActionButton[] _mainActions;
    private readonly ActionButton[] _fallbackActions;
    private ActionButton[] _actions;
    private double _age;
    private bool _showing;
    private bool _wasVisible;
    private bool _dragging;
    private bool _lowArmed;
    private double _lineOffset;
    private double _lineOpacity = 1;
    private double _frozenOpacity = 1;
    private double _previewOpacity;
    private bool _previewingLatched;
    private double _lastSeconds;
    private double _pulseStart;
    private int _rawLength;
    private string _frozen = "";
    private ActionsMode _actionsMode;
    private double _actsAge;
    private OverlayPalette _palette = OverlayPalette.Dark;

    // 玻璃绘制结果缓存：色调与配色不变时不再每帧重建画刷与投影（详见 PaintGlass）。
    private bool _glassPainted;
    private PanelTone _glassTone;
    private OverlayPalette _glassPalette;

    // 覆盖层动画相位起点：进入当前色调那一刻归零，对应原型的 CSS infinite 从元素出现时起算。
    private PanelTone _phaseTone;
    private double _phaseStart;

    public PanelWindow()
    {
        InitializeComponent();
        AppIcon.Apply(this);
        // 两套按钮：主按钮（待发送）与降级按钮（发送失败），同时只会显一套。
        // “复制”两边都要用，所以它是一个实例被两套共用，由 _actions 指向当前生效的那套。
        _mainActions = [SendButton, PolishButton, ClearButton, CopyButton];
        _fallbackActions = [CopyButton, CloseButton];
        _actions = _mainActions;

        // 四周投影留白只在这里定一次：定位计算（PanelGeometry）与布局必须用同一组数字，
        // 分两处写就会出现「玻璃偏离胶囊圆心」这种最难查的偏移。
        Stage.Margin = new Thickness(
            PanelGeometry.InsetLeft,
            PanelGeometry.InsetTop,
            PanelGeometry.InsetRight,
            PanelGeometry.InsetBottom);

        // 变换对象在代码里建：XAML 里给 TransformGroup 的子项起名字不会生成字段，
        // 想逐帧改 ScaleX/Y 就必须自己持有实例。
        Glass.RenderTransform = new TransformGroup { Children = { _glassScale, _glassShift } };
        Glass.RenderTransformOrigin = new RelativePoint(0.5, 1.3, RelativeUnit.Relative);
        Divider.RenderTransform = _dividerScale;

        // 正文色按原型固定：#E9F6F1 正文、#8FF5D4 定稿、#8FA8A0 弱色提示。
        // 不再跟随主窗口主题与 ui.panelTextRgb：深色玻璃上落黑字直接读不出来，
        // 而悬浮层是盖在任意桌面上的独立视觉，不能依赖主窗口的配色假设。
        ApplyTextColors(OverlayPalette.Dark);

        Opened += (_, _) =>
        {
            WindowChrome.ApplyFloating(this);
            // 与胶囊同一理由：X11 下声明归属并跟随当前虚拟桌面，否则切工作区后面板也一起消失。
            // 面板是懒创建（第一次需要时 Show），Opened 只会在那时触发一次；
            // 之后显隐只改 IsVisible、不再重新映射，所以归属只需在这里声明一次，
            // 但「跟随」要持续生效——用户可能在任何时刻切桌面。
            X11Workspace.Apply(this);
        };
        Closed += (_, _) => X11Workspace.Detach(this);
        ReadOnlyText.DoubleTapped += (_, _) =>
        {
            if (DataContext is ShellViewModel viewModel)
            {
                viewModel.BeginEditCommand.Execute(null);
            }
        };
        KeyDown += OnKeyDown;
    }

    /// <summary>用户拖过面板后不再自动归位，避免布局帧把手放的位置吸回去。</summary>
    public bool HasCustomPosition { get; private set; }

    public bool IsDragging => _dragging;

    /// <summary>玻璃卡片在窗口内的偏移，供 <see cref="PanelGeometry"/> 反算窗口坐标。</summary>
    public Thickness GlassInset => Stage.Margin;

    /// <summary>玻璃当前的实际大小（逻辑像素）。</summary>
    public Size GlassSize => Glass.Bounds.Size;

    public void ClearCustomPosition() => HasCustomPosition = false;

    public void Advance(ShellViewModel viewModel, bool reduceMotion, double seconds)
    {
        var dt = Math.Clamp(seconds - _lastSeconds, 0, 0.05);
        _lastSeconds = seconds;

        // 显隐判据全部集中在 ViewModel（IsPanelVisible）：窗口不再重复拼条件，
        // 否则语音唤醒常驻 Listening 会被两处分别当成「正在采集」，面板就永远收不起来。
        var show = viewModel.IsPanelVisible;
        if (!show)
        {
            HasCustomPosition = false;
            // 隐藏后重置：下次弹出时第一帧就要重新断言一次置顶，不能等上一个间隔走完。
            _topmost.Reset();
        }

        // 置顶重申（仅 Windows 有实际动作，其他平台是空实现）。
        //
        // 判 IsVisible 而不是光看 show：本帧才把 IsVisible 置 true（“show && !_wasVisible”分支在后面），
        // 那一帧对尚未映射的窗口调 SetWindowPos 是空操作，却会把节流计数吃掉——
        // 结果就是弹出后要等满 0.5 s 才会真正断言一次。加 IsVisible 后推迟一帧（~16 ms），
        // 弹出那一帧的置顶由 XAML 的 Topmost 与 Opened 里的 ApplyFloating 负责，不留空挡。
        //
        // 为什么要重申：改扩展样式会让 Z 序回落，而同层的其他置顶窗口（后启动的、
        // 被用户手动“保持在其他窗口前面”的）也会把面板压下去，平台层又没有“我被盖住了”
        // 这种事件可监听。原因详述见 WindowChrome.Topmost.cs。
        if (show && IsVisible && _topmost.TryTake(seconds))
        {
            WindowChrome.EnsureTopmost(this);
        }

        ApplyPalette(viewModel);
        var tone = PanelToneMap.Resolve(
            viewModel.Status,
            viewModel.IsSpeaking,
            viewModel.OutputCopied,
            viewModel.HasOverlayWarning,
            viewModel.HasTranscriptionHint || viewModel.HasPolishFailure,
            viewModel.IsVoiceAwake);
        PaintGlass(tone);
        if (tone != _phaseTone)
        {
            _phaseTone = tone;
            _phaseStart = seconds;
        }

        PaintOverlay(tone, seconds - _phaseStart, reduceMotion);

        if (reduceMotion)
        {
            _showing = show;
            _wasVisible = show;
            IsVisible = show;
            Opacity = show ? 1 : 0;
            _glassScale.ScaleX = 1;
            _glassScale.ScaleY = 1;
            _glassShift.Y = 0;
            SyncActions(viewModel, reduceMotion: true, dt, snap: true);
            AnimateLines(viewModel, dt, snap: true);
            PaintConfidence(viewModel, seconds, snap: true);
            return;
        }

        if (show != _showing)
        {
            _showing = show;
            _age = 0;
        }

        _age += dt;

        if (show && !_wasVisible)
        {
            // 从隐藏到显示：先让窗口可见，内容才有尺寸；否则第一帧玻璃是 0×0，
            // 弹出动画会从一个点上炸开。
            IsVisible = true;
        }

        _wasVisible = show;

        // 原型 opacity 与 transform 是两条独立过渡（.16s / .24s），必须分别取。
        var opacity = PanelMotion.Opacity(_age, show, reduceMotion);
        Opacity = opacity;
        if (!show && opacity <= 0.001)
        {
            IsVisible = false;
        }

        var transform = PanelMotion.Progress(_age, show, reduceMotion);
        var scale = PanelMotion.Scale(transform, reduceMotion);
        _glassScale.ScaleX = scale;
        _glassScale.ScaleY = scale;
        _glassShift.Y = PanelMotion.Shift(transform, reduceMotion);

        SyncActions(viewModel, reduceMotion, dt, snap: false);
        PaintConfidence(viewModel, seconds, snap: false);
    }

    /// <summary>
    /// 动作区显隐与动画。三处联动必须同时成立，否则会看到原型明确要避免的错位：
    /// 没有按钮却有一条横线、按钮已经在了线还没画、或者这一轮的按钮沿用上一轮的进度。
    /// <para>
    /// 两套按钮互斥：主按钮（发送/整理/清空/复制）只在「整理完成·待发送」出现；
    /// 发送失败后换成降级按钮（复制/收起）。原型里这是两个独立形态，
    /// 同时出现会让「发送」在刚失败之后再给一次，用户只会撞同一个错。
    /// </para>
    /// </summary>
    private void SyncActions(ShellViewModel viewModel, bool reduceMotion, double dt, bool snap)
    {
        var wanted = viewModel.ShowPanelActions ? ActionsMode.Main
            : viewModel.ShowCopyFallback ? ActionsMode.Fallback
            : ActionsMode.None;

        if (wanted != _actionsMode)
        {
            _actionsMode = wanted;
            // 新的一轮从头开始：横隔条归零、按钮按序号重新级联。
            _actsAge = 0;
            Divider.Opacity = 0;
            _dividerScale.ScaleX = 0.5;
            ApplyActionsMode(wanted);
            if (wanted == ActionsMode.None)
            {
                foreach (var button in _mainActions)
                {
                    button.PopProgress = 0;
                }

                foreach (var button in _fallbackActions)
                {
                    button.PopProgress = 0;
                }
            }
        }

        if (wanted == ActionsMode.None)
        {
            Acts.IsVisible = false;
            return;
        }

        Acts.IsVisible = true;
        _actsAge = snap ? 1 : _actsAge + dt;

        for (var i = 0; i < _actions.Length; i++)
        {
            _actions[i].PopProgress = PanelMotion.ButtonPop(_actsAge, i, reduceMotion);
        }

        Divider.Opacity = PanelMotion.DividerOpacity(_actsAge, reduceMotion);
        _dividerScale.ScaleX = PanelMotion.DividerScaleX(_actsAge, reduceMotion);
    }

    /// <summary>
    /// 按当前形态切换哪几个按钮可见，并把 <see cref="_actions"/> 指向本套按钮的弹出顺序。
    /// <para>
    /// XAML 里五个按钮排成一行（发送 / 整理 / 清空 / 复制 / 收起），
    /// 降级态只留后两个，于是视觉顺序正好是「复制、收起」，不需要另外排一层容器。
    /// </para>
    /// </summary>
    private void ApplyActionsMode(ActionsMode mode)
    {
        var main = mode == ActionsMode.Main;
        var fallback = mode == ActionsMode.Fallback;
        SendButton.IsVisible = main;
        PolishButton.IsVisible = main;
        ClearButton.IsVisible = main;
        CopyButton.IsVisible = main || fallback;
        CloseButton.IsVisible = fallback;
        _actions = fallback ? _fallbackActions : _mainActions;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {

        if (DataContext is not ShellViewModel viewModel || !viewModel.IsEditing)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            viewModel.CancelEditCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            viewModel.CommitEditCommand.Execute(null);
            e.Handled = true;
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (IsInteractive(e.Source) || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        // 用户开始拖动后保留该位置，避免布局帧吸回锚点。
        HasCustomPosition = true;
        _dragging = true;
        try
        {
            BeginMoveDrag(e);
        }
        finally
        {
            _dragging = false;
        }
    }

    private static bool IsInteractive(object? source)
    {
        var current = source as StyledElement;
        while (current is not null)
        {
            if (current is Button or TextBox)
            {
                return true;
            }

            current = current.Parent;
        }

        return false;
    }
}

/// <summary>
/// 动作区当前该显哪一套按钮。
/// </summary>
internal enum ActionsMode
{
    /// <summary>不显示动作区（说话 / 转写 / 整理 / 回填 / 空面板 / 编辑中）。</summary>
    None = 0,

    /// <summary>待发送：「发送 / 整理 / 清空 / 复制」。</summary>
    Main = 1,

    /// <summary>发送失败：「复制 / 收起」。与 <see cref="Main"/> 互斥。</summary>
    Fallback = 2,
}
