using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Models;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Controls;

/// <summary>
/// 悬浮胶囊。圆环、波形和状态图标都在同一帧里画，动画由外部 16ms 节拍推进。
/// </summary>
public sealed class CapsuleControl : Control
{
    private const int WaveCount = 7;
    private double _breath;
    private double _width = 48;
    private double _targetWidth = 48;
    private double _sweep;
    private bool _reduceMotion;
    private readonly double[] _bars = new double[WaveCount];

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
        if (!_reduceMotion)
        {
            _breath = 0.08 * Math.Sin(seconds / 3.2 * Math.PI * 2);
            var expanding = _targetWidth > _width;
            var stiffness = expanding ? 380d : 300d;
            var damping = expanding ? 30d : 34d;
            var step = 1 - Math.Exp(-stiffness / Math.Max(1, damping) / 16);
            _width += (_targetWidth - _width) * Math.Clamp(step, 0.05, 0.4);
            _sweep = (seconds % 1.6) / 1.6;
            var vm = DataContext as ShellViewModel;
            var level = vm?.Level ?? 0;
            for (var i = 0; i < WaveCount; i++)
            {
                var phase = Math.Sin(seconds * 8 + i * 0.7);
                var target = vm?.IsSpeaking == true ? 6 + Math.Clamp(level, 0, 1) * 18 * (0.45 + 0.55 * Math.Abs(phase)) : 4;
                _bars[i] += (target - _bars[i]) * 0.35;
            }
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var vm = DataContext as ShellViewModel;
        var state = vm?.Status ?? AppState.Bootstrapping;
        var color = ColorOf(state, vm);
        var height = Bounds.Height;
        var centerY = height / 2;
        var ringRadius = Math.Min(24, height * 0.32) * (1 + (vm?.IsIdle == true && !_reduceMotion ? _breath : 0));
        if (vm?.IsSpeaking == true)
        {
            ringRadius += Math.Clamp(vm.Level, 0, 1) * 6;
        }

        var expanded = _width > 90;
        var ringX = expanded ? Bounds.Width - 36 : Bounds.Width / 2;
        var center = new Point(ringX, centerY);
        context.DrawEllipse(
            new SolidColorBrush(Color.FromArgb(40, color.R, color.G, color.B)),
            null,
            center,
            ringRadius + 8,
            ringRadius + 8);
        context.DrawEllipse(new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)), new Pen(new SolidColorBrush(color), 2, null, PenLineCap.Flat, PenLineJoin.Miter, 10), center, ringRadius, ringRadius);
        DrawIcon(context, IconOf(state, vm), center, color);
        if (vm?.IsWarming == true)
        {
            DrawSweep(context, center, ringRadius, color);
            DrawText(context, vm.WarmupSeconds + "s", new Point(center.X - 12, center.Y + ringRadius + 2), color);
        }

        if (!expanded)
        {
            return;
        }

        var left = 16d;
        var gap = 8d;
        for (var i = 0; i < WaveCount; i++)
        {
            var barHeight = Math.Max(4, _bars[i]);
            var rect = new Rect(left + i * gap, centerY - barHeight / 2, 4, barHeight);
            context.FillRectangle(new SolidColorBrush(color), rect, 2);
        }

        if (vm is not null)
        {
            DrawText(context, vm.CharCount + " 字", new Point(left, centerY + 16), color);
        }
    }

    private void DrawSweep(DrawingContext context, Point center, double radius, Color color)
    {
        var pen = new Pen(new SolidColorBrush(color), 2, null, PenLineCap.Flat, PenLineJoin.Miter, 10);
        var start = _sweep * Math.PI * 2 - Math.PI / 2;
        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            figure.BeginFigure(PointOn(center, radius, start), false);
            figure.ArcTo(
                PointOn(center, radius, start + 1.4),
                new Size(radius, radius),
                0,
                false,
                SweepDirection.Clockwise);
        }

        context.DrawGeometry(null, pen, geometry);
    }

    private static void DrawIcon(DrawingContext context, Geometry? icon, Point center, Color color)
    {
        if (icon is null)
        {
            return;
        }

        var bounds = icon.Bounds;
        var scale = 16 / Math.Max(bounds.Width, bounds.Height);
        var transform = new MatrixTransform(Matrix.CreateTranslation(-bounds.Center.X, -bounds.Center.Y)
            * Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation(center.X, center.Y));
        using (context.PushTransform(transform.Matrix))
        {
            context.DrawGeometry(null, new Pen(new SolidColorBrush(color), 1.75, null, PenLineCap.Round, PenLineJoin.Round, 10), icon);
        }
    }

    private static void DrawText(DrawingContext context, string text, Point origin, Color color)
    {
        var formatted = new FormattedText(
            text,
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default),
            11,
            new SolidColorBrush(color));
        context.DrawText(formatted, origin);
    }

    private static Point PointOn(Point center, double radius, double angle) =>
        new(center.X + Math.Cos(angle) * radius, center.Y + Math.Sin(angle) * radius);

    private static Color ColorOf(AppState state, ShellViewModel? vm)
    {
        if (vm?.IsSpeaking == true)
        {
            return Color.Parse("#1F6B4A");
        }

        return state switch
        {
            AppState.Degraded or AppState.Faulted => Color.Parse("#DC3535"),
            AppState.Warming => Color.Parse("#C4A35A"),
            AppState.Transcribing or AppState.Polishing or AppState.Injecting => Color.Parse("#3D6B99"),
            _ => Color.Parse("#1F6B4A"),
        };
    }

    private static Geometry? IconOf(AppState state, ShellViewModel? vm)
    {
        if (vm?.IsSpeaking == true)
        {
            return ArcIcons.Activity;
        }

        return state switch
        {
            AppState.Warming => ArcIcons.LoaderCircle,
            AppState.Transcribing or AppState.Polishing or AppState.Injecting => ArcIcons.Ellipsis,
            AppState.Degraded or AppState.Faulted => ArcIcons.TriangleAlert,
            _ => ArcIcons.Mic,
        };
    }
}
