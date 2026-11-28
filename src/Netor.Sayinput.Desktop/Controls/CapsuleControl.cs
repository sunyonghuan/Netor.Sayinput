using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Controls;

/// <summary>
/// 悬浮胶囊的自绘圆环。动画由外部 16ms 节拍驱动，不用 GIF。
/// 弹簧是近似插值，不是 Arc 的弹簧引擎。
/// </summary>
public sealed class CapsuleControl : Control
{
    private double _breath;
    private double _width = 48;
    private double _targetWidth = 48;
    private bool _reduceMotion;

    public double CurrentWidth => _width;

    public void Apply(ShellViewModel viewModel, bool reduceMotion)
    {
        _reduceMotion = reduceMotion;
        _targetWidth = viewModel.IsSpeaking ? 200 : viewModel.Settings.Draft.OverlaySizePx;
        if (_reduceMotion)
        {
            _width = _targetWidth;
            _breath = 0;
        }

        InvalidateVisual();
    }

    public void Advance(double seconds)
    {
        if (_reduceMotion)
        {
            return;
        }

        _breath = 0.08 * Math.Sin(seconds / 3.2 * Math.PI * 2);
        var stiffness = _targetWidth > _width ? 380d : 300d;
        var damping = _targetWidth > _width ? 30d : 34d;
        var step = 1 - Math.Exp(-seconds * stiffness / Math.Max(1, damping) / 16);
        _width += (_targetWidth - _width) * Math.Clamp(step, 0.05, 0.4);
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var vm = DataContext as ShellViewModel;
        var state = vm?.Status ?? AppState.Bootstrapping;
        var color = state switch
        {
            AppState.Degraded or AppState.Faulted => Color.Parse("#DC3535"),
            AppState.Warming => Color.Parse("#C4A35A"),
            AppState.Transcribing or AppState.Polishing or AppState.Injecting => Color.Parse("#3D6B99"),
            _ => Color.Parse("#1F6B4A"),
        };
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var radius = Math.Min(24, Bounds.Height * 0.28) * (1 + _breath);
        var level = vm?.Level ?? 0;
        if (vm?.IsSpeaking == true)
        {
            radius += Math.Clamp(level, 0, 1) * 6;
        }

        context.DrawEllipse(
            new SolidColorBrush(Color.FromArgb(40, color.R, color.G, color.B)),
            null,
            center,
            radius + 8,
            radius + 8);
        context.DrawEllipse(new SolidColorBrush(color), new Pen(Brushes.White, 1.5), center, radius, radius);
    }
}
