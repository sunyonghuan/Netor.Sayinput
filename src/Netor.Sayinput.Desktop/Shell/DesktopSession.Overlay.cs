using Avalonia;
using Avalonia.Controls;
using Netor.Sayinput.Desktop.Views;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>
/// 悬浮窗（胶囊 + 玻璃面板）的落位与每帧同步。
/// <para>
/// 单独成 partial 文件：这一段同时依赖 DPI、工作区、胶囊尺寸与面板实测大小，
/// 逻辑自成一个整体；与托盘、退出、更新混在一个文件里既超长，也让「面板为什么在这里」难追。
/// </para>
/// </summary>
public sealed partial class DesktopSession
{
    /// <summary>
    /// 胶囊落位：工作区水平居中、靠下方。
    /// <para>
    /// 顺序很关键：先把窗口改成最终边长，再算左上角。
    /// 反过来做的话，<see cref="OverlayWindow.FitSize"/> 会在下一帧发现尺寸不符，
    /// 并把「保持圆心不动」的半增量补偿叠到已经摆好的位置上，胶囊整体就偏了（实测 6px）。
    /// </para>
    /// </summary>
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
        var metrics = CapsuleMetrics.For(Settings.Current.Ui.OverlaySizePx);
        var side = metrics.WindowSide;
        _overlay.ApplyLogicalSide(side);
        _overlay.Position = OverlayPlacement.Resolve(
            screen,
            Settings.Current.Ui.OverlayOffset,
            side,
            side,
            metrics.AnchorInset);
    }

    /// <summary>每帧同步面板：显隐推进 + 跟随胶囊重定位。</summary>
    private void SyncPanel(double seconds)
    {
        if (_panel is null || _overlay is null)
        {
            return;
        }

        // 面板懒创建：未显示过就只在需要时 Show 一次。启动就 Show 会让用户开机即见一个透明空面板。
        if (!_panelShown)
        {
            if (!Shell.IsPanelVisible)
            {
                return;
            }

            _panel.Show();
            _panelShown = true;
        }

        var reduce = MotionPreference.Reduce(Settings.Current.Ui.ReduceMotion, Shell.Settings.Draft.PanelFontPx);
        Shell.Chrome.Apply(Shell.IsDark, Settings.Current.Ui);
        _panel.Advance(Shell, reduce, seconds);
        if (_panel.HasCustomPosition || _panel.IsDragging || !_panel.IsVisible)
        {
            return;
        }

        PlacePanel();
    }

    /// <summary>
    /// 面板玻璃水平居中于胶囊圆心、底边落在圆心上方「胶囊半宽 + 20」（原型 <c>.panel-wrap</c>）。
    /// <para>
    /// 锚点用胶囊窗口的实际矩形算出，所以胶囊尺寸一变、DPI 一变，间距都会跟着重算，
    /// 不会出现「胶囊缩小后两者之间留一条空缝」或「胶囊变大后压在面板上」。
    /// </para>
    /// </summary>
    private void PlacePanel()
    {
        if (_panel is null || _overlay is null)
        {
            return;
        }

        var screen = _overlay.Screens.ScreenFromWindow(_overlay) ?? _overlay.Screens.Primary;
        if (screen is null || _panel.GlassSize.Width < 1)
        {
            return;
        }

        var scale = screen.Scaling;
        var area = OverlayPlacement.Span(screen);
        var metrics = CapsuleMetrics.For(Settings.Current.Ui.OverlaySizePx);
        var (windowWidth, windowHeight) = PanelGeometry.WindowSize(
            _panel.GlassSize.Width,
            _panel.GlassSize.Height);

        var anchorX = _overlay.Position.X + OverlayGeometry.Physical((int)Math.Round(_overlay.Width), scale) / 2;
        var anchorY = _overlay.Position.Y + OverlayGeometry.Physical((int)Math.Round(_overlay.Height), scale) / 2;

        var place = PanelGeometry.Place(
            area,
            anchorX,
            anchorY,
            OverlayGeometry.Physical(PanelGeometry.Gap(metrics), scale),
            OverlayGeometry.Physical(windowWidth, scale),
            OverlayGeometry.Physical(windowHeight, scale),
            OverlayGeometry.Physical(PanelGeometry.InsetLeft, scale),
            OverlayGeometry.Physical(PanelGeometry.InsetRight, scale),
            OverlayGeometry.Physical(PanelGeometry.InsetBottom, scale));
        _panel.Position = new PixelPoint(place.X, place.Y);
    }

    /// <summary>记住胶囊位置：存「水平偏移 + 距底距离」，不是绝对坐标。</summary>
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

        var metrics = CapsuleMetrics.For(Settings.Current.Ui.OverlaySizePx);
        var offset = OverlayPlacement.Format(
            screen,
            _overlay.Position,
            (int)_overlay.Bounds.Width,
            (int)_overlay.Bounds.Height,
            metrics.AnchorInset);
        _ = Settings.SaveAsync(OverlayPlacement.WithOffset(Settings.Current, offset), CancellationToken.None);
    }
}
