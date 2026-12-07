using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Netor.Sayinput.Desktop.Controls;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.ViewModels;

namespace Netor.Sayinput.Desktop.Views;

/// <summary>
/// 面板玻璃与正文的绘制：底色、描边、投影、文字色、行入场、低置信度提示。
/// <para>
/// 单独成 partial 文件：这些方法只把「当前该是什么颜色/位置」写到控件上，
/// 不决定显隐与动作区时序（那些在 <c>PanelWindow.axaml.cs</c>）。
/// 分开之后两边都能落在 400 行以内，也便于按「视觉」与「时序」分别核对原型。
/// </para>
/// </summary>
public partial class PanelWindow
{
    private void ApplyPalette(ShellViewModel viewModel)
    {
        var palette = OverlayPalette.Floating(Accessibility.HighContrast);
        if (palette.Equals(_palette))
        {
            return;
        }

        _palette = palette;
        foreach (var button in _actions)
        {
            button.Palette = palette;
        }

        Overlay.Palette = palette;
        ApplyTextColors(palette);
    }

    /// <summary>正文与提示行的文字色统一在这里写：所有文字都落在同一块深色玻璃上。</summary>
    private void ApplyTextColors(OverlayPalette palette)
    {
        CleanText.Foreground = new SolidColorBrush(palette.Ink);
        RawText.Foreground = new SolidColorBrush(palette.Ink);
        FrozenText.Foreground = new SolidColorBrush(palette.SealedInk);
        // 草稿层用次要色：它在变，不能让用户误以为已是可发送的文字。
        PreviewText.Foreground = new SolidColorBrush(palette.Muted);

        // 提示行是辅助信息，用语义色 + 弱色：失败 / 低置信度用 err，其余用 muted。
        var muted = new SolidColorBrush(palette.Muted);
        var err = new SolidColorBrush(palette.Err);
        LowConfText.Foreground = err;
        PolishFailureText.Foreground = err;
        CopyFailedText.Foreground = err;
        TranscriptionHintText.Foreground = muted;
        DeliveryHintText.Foreground = muted;
        PasteHintText.Foreground = muted;
    }

    /// <summary>
    /// 玻璃底色、描边与投影。色调只改描边色，不改底色：
    /// 底色一变整块玻璃的明度就跳，在高对比壁纸上会显得闪。原型也是同一个做法（只换 border-color）。
    /// <para>
    /// 结果按「色调 + 配色」缓存：这个方法每帧都被调用，而每帧新建
    /// <see cref="LinearGradientBrush"/> 与 <see cref="BoxShadows"/> 会重写
    /// <see cref="Border.Background"/> 与 <see cref="Border.BoxShadow"/>，
    /// 把一层本来完全静止的玻璃每帧都标记为新对象——投影层因此反复重建，
    /// 在部分后端上表现为轻微频闪。色调不变的绝大多数帧现在什么都不写。
    /// </para>
    /// </summary>
    private void PaintGlass(PanelTone tone)
    {
        var palette = _palette;
        if (_glassPainted && tone == _glassTone && palette.Equals(_glassPalette))
        {
            return;
        }

        _glassPainted = true;
        _glassTone = tone;
        _glassPalette = palette;

        var color = tone switch
        {
            PanelTone.Failed => palette.Err,
            PanelTone.Warn => palette.Warn,
            _ => palette.Accent,
        };
        var alpha = tone switch
        {
            PanelTone.Failed => 0.66,
            PanelTone.Warn => 0.62,
            PanelTone.Live => 0.40,
            PanelTone.Busy => 0.30,
            _ => 0.20,
        };

        Glass.BorderBrush = new SolidColorBrush(OverlayPalette.Fade(color, alpha));
        Glass.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            {
                new GradientStop(palette.GlassTop, 0),
                new GradientStop(palette.GlassBottom, 1),
            },
        };

        // box-shadow:0 10px 26px rgba(0,0,0,.44), inset 0 1px 0 rgba(255,255,255,.08)
        // 外层投影与内高光都交给 Border 的 BoxShadow：它原生支持模糊，
        // 内高光用 IsInset 表达，比自绘叠圆干净。
        Glass.BoxShadow = BuildGlassShadow(palette);
    }

    private static BoxShadows BuildGlassShadow(OverlayPalette palette) =>
        new(
            new BoxShadow
            {
                OffsetX = 0,
                OffsetY = 10,
                Blur = 26,
                Spread = 0,
                Color = palette.BoxShadow,
            },
            [
                new BoxShadow
                {
                    OffsetX = 0,
                    OffsetY = 1,
                    Blur = 0,
                    Spread = 0,
                    Color = palette.CoreHighlight,
                    IsInset = true,
                },
            ]);

    /// <summary>
    /// 覆盖层动画相位。原型是 CSS <c>infinite</c>：动画从元素出现的那一刻起算，
    /// 所以这里传「进入当前色调后的秒数」而不是全局时钟。
    /// <para>
    /// 用全局时钟的话，录音开始时扫光会落在任意相位上——光斑直接出现在玻璃中间，
    /// 看起来就是「凭空闪一下」。从 0 起算则每次都是完整一遍：光斑从左边界外进入，
    /// 中间最亮，再从右边界外离场，与 <see cref="PanelSheen"/> 的无缝行程一起保证循环连续。
    /// </para>
    /// </summary>
    private void PaintOverlay(PanelTone tone, double phase, bool reduceMotion)
    {
        Overlay.Tone = tone;
        Overlay.Seconds = phase;
        Overlay.ReduceMotion = reduceMotion;
    }

    private void AnimateLines(ShellViewModel viewModel, double dt, bool snap)
    {
        if (snap)
        {
            _rawLength = viewModel.RawPreview.Length;
            _frozen = viewModel.Frozen;
            _lineOffset = 0;
            _lineOpacity = 1;
            _frozenOpacity = 1;
            _previewingLatched = viewModel.IsPreviewing;
            _previewOpacity = viewModel.IsPreviewing ? 1 : 0;
        }
        else
        {
            // 新一句追加时，新行从下方 6px 淡入（原型「新句淡入 150ms」）。
            // 只看已落缓冲的 RawPreview：草稿每 60 ms 整段换一次，跟它走会变成每帧重播入场动画。
            if (viewModel.RawPreview.Length > _rawLength)
            {
                _lineOffset = 6;
                _lineOpacity = 0;
            }

            _rawLength = viewModel.RawPreview.Length;
            _lineOffset = Spring(_lineOffset, 0, 420, 28);
            _lineOpacity = Math.Min(1, _lineOpacity + dt / 0.15);

            if (!string.Equals(_frozen, viewModel.Frozen, StringComparison.Ordinal))
            {
                _frozen = viewModel.Frozen;
                _frozenOpacity = 0;
            }

            _frozenOpacity = Math.Min(1, _frozenOpacity + dt / 0.22);

            // 草稿层只在自己的出现沿上淡入一次：字变了不重播，否则每 60 ms 抖一下。
            var previewing = viewModel.IsPreviewing;
            if (previewing && !_previewingLatched)
            {
                _previewOpacity = 0;
            }

            _previewingLatched = previewing;
            _previewOpacity = previewing ? Math.Min(1, _previewOpacity + dt / 0.12) : 0;
        }

        RawText.Opacity = _lineOpacity;
        RawText.Margin = new Thickness(0, _lineOffset, 0, 0);
        FrozenText.Opacity = _frozenOpacity;
        PreviewText.Opacity = _previewOpacity;
    }

    private void PaintConfidence(ShellViewModel viewModel, double seconds, bool snap)
    {
        if (!viewModel.IsLowConfidence)
        {
            _lowArmed = false;
            FrozenBox.BorderBrush = Brushes.Transparent;
            return;
        }

        if (!_lowArmed)
        {
            _lowArmed = true;
            _pulseStart = seconds;
        }

        var elapsed = seconds - _pulseStart;
        var alpha = 0.7;
        if (!snap && elapsed <= 0.6)
        {
            // 定稿区描边染红，脉动 2 次（原型 lowConf 提示）。
            var wave = Math.Abs(Math.Sin(elapsed / 0.6 * Math.PI * 2));
            alpha = 0.16 + 0.7 * wave;
        }

        FrozenBox.BorderBrush = new SolidColorBrush(OverlayPalette.Fade(_palette.Err, alpha));
    }

    /// <summary>
    /// 行入场的指数逼近：按 stiffness / damping 算出每帧步长，
    /// 夹在 0.05–0.4 之间，保证既不会一帧跳到位、也不会慢到看不出在动。
    /// </summary>
    private static double Spring(double current, double target, double stiffness, double damping)
    {
        var step = 1 - Math.Exp(-stiffness / Math.Max(1, damping) / 16d);
        return current + (target - current) * Math.Clamp(step, 0.05, 0.4);
    }
}
