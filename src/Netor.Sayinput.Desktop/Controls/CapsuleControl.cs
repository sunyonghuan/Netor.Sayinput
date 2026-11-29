using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Models;
using TKCode.Arc;

namespace Netor.Sayinput.Desktop.Controls;

/// <summary>
/// 悬浮胶囊。圆环、波形和状态图标同一帧绘制。
/// 展开、呼吸、心跳、波形、三点、点头和抖动都由外部 16ms 节拍推进。
/// </summary>
public sealed class CapsuleControl : Control
{
    private const int WaveCount = 7;
    private readonly double[] _bars = new double[WaveCount];
    private double _breath;
    private double _width = 48;
    private double _targetWidth = 48;
    private double _ring = 24;
    private double _sweep;
    private double _now;
    private double _collapseAt = -1;
    private double _nodUntil = -1;
    private double _shakeUntil = -1;
    private double _nod;
    private double _shake;
    private int _nodToken;
    private int _shakeToken;
    private bool _speaking;
    private bool _reduceMotion;

    public double CurrentWidth => _width;

    public void Apply(ShellViewModel viewModel, bool reduceMotion)
    {
        _reduceMotion = reduceMotion;
        var idle = Math.Clamp(viewModel.Settings.Draft.OverlaySizePx, 32, 96);
        var recording = viewModel.IsSpeaking && !viewModel.IsWarming;
        if (viewModel.IsWarming)
        {
            _targetWidth = idle;
            _collapseAt = -1;
            _speaking = false;
        }
        else if (recording)
        {
            _targetWidth = 200;
            _collapseAt = -1;
            _speaking = true;
        }
        else if (_speaking)
        {
            _speaking = false;
            _collapseAt = _now + 1.2;
        }
        else if (_collapseAt < 0)
        {
            _targetWidth = idle;
        }

        if (viewModel.Motion.NodToken != _nodToken)
        {
            _nodToken = viewModel.Motion.NodToken;
            _nodUntil = _now + 0.4;
        }

        if (viewModel.Motion.ShakeToken != _shakeToken)
        {
            _shakeToken = viewModel.Motion.ShakeToken;
            _shakeUntil = _now + 0.4;
        }

        if (_reduceMotion)
        {
            _width = recording ? 200 : idle;
            _targetWidth = _width;
            _collapseAt = -1;
            _breath = 0;
            _nod = 0;
            _shake = 0;
            _ring = idle / 2d;
        }

        InvalidateVisual();
    }

    public void Advance(double seconds)
    {
        var idle = DataContext is ShellViewModel viewModel
            ? Math.Clamp(viewModel.Settings.Draft.OverlaySizePx, 32, 96)
            : 48;
        if (!_reduceMotion)
        {
            if (_collapseAt >= 0 && seconds >= _collapseAt)
            {
                _targetWidth = idle;
                _collapseAt = -1;
            }

            _breath = 0.08 * Math.Sin(seconds / 3.2 * Math.PI * 2);
            var expanding = _targetWidth > _width;
            _width = Spring(_width, _targetWidth, expanding ? 380 : 300, expanding ? 30 : 34);
            _sweep = (seconds % 1.6) / 1.6;
            var shellVm = DataContext as ShellViewModel;
            var speaking = shellVm is { IsSpeaking: true, IsWarming: false };
            var level = shellVm?.Level ?? 0;
            _ring = Spring(_ring, idle / 2d + (speaking ? Math.Clamp(level, 0, 1) * 8 : 0), 480, 22);
            for (var i = 0; i < WaveCount; i++)
            {
                var phase = Math.Sin(seconds * 8 + i * 0.7);
                var target = speaking ? 6 + Math.Clamp(level, 0, 1) * 18 * (0.45 + 0.55 * Math.Abs(phase)) : 4;
                _bars[i] = Spring(_bars[i], target, 600, 26);
            }

            _nod = Offset(_nodUntil, seconds, static t => -4 * Math.Abs(Math.Sin(t * Math.PI * 2)));
            _shake = Offset(_shakeUntil, seconds, static t => 3 * Math.Sin(t * Math.PI * 6));
        }

        _now = seconds;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        using (context.PushTransform(Matrix.CreateTranslation(_shake, _nod)))
        {
            Draw(context);
        }
    }

    private void Draw(DrawingContext context)
    {
        var vm = DataContext as ShellViewModel;
        var state = vm?.Status ?? AppState.Bootstrapping;
        var color = ColorOf(state, vm);
        var centerY = Bounds.Height / 2;
        var expanded = _width > 90;
        var ringX = expanded ? Bounds.Width - 36 : Bounds.Width / 2;
        var center = new Point(ringX, centerY);
        var radius = _reduceMotion ? Math.Min(24, Bounds.Height * 0.32) : _ring;
        if (vm?.IsIdle == true && !_reduceMotion)
        {
            radius *= 1 + _breath;
        }

        var shell = vm?.IsDark == true ? Color.FromArgb(230, 27, 36, 48) : Color.FromArgb(230, 255, 255, 255);
        if (Accessibility.HighContrast)
        {
            shell = vm?.IsDark == true ? Colors.Black : Colors.White;
        }

        context.DrawEllipse(new SolidColorBrush(Color.FromArgb(40, color.R, color.G, color.B)), null, center, radius + 8, radius + 8);
        context.DrawEllipse(
            new SolidColorBrush(shell),
            new Pen(new SolidColorBrush(color), 2, null, PenLineCap.Flat, PenLineJoin.Miter, 10),
            center,
            radius,
            radius);
        if (vm?.IsTranscribing == true && vm.IsSpeaking != true)
        {
            DrawDots(context, center, color);
        }
        else
        {
            DrawIcon(context, IconOf(state, vm), center, color);
        }

        if (vm?.IsWarming == true)
        {
            DrawSweep(context, center, radius, color);
            DrawText(context, vm.WarmupSeconds + "s", new Point(center.X - 12, center.Y + radius + 2), color);
        }

        if (!expanded)
        {
            return;
        }

        var left = 16d;
        for (var i = 0; i < WaveCount; i++)
        {
            var barHeight = Math.Max(4, _bars[i]);
            context.FillRectangle(new SolidColorBrush(color), new Rect(left + i * 8, centerY - barHeight / 2, 4, barHeight), 2);
        }

        if (vm is not null)
        {
            DrawText(context, vm.CharCount + " 字", new Point(left, centerY + 16), color);
        }
    }

    private void DrawDots(DrawingContext context, Point center, Color color)
    {
        var brush = new SolidColorBrush(color);
        for (var i = 0; i < 3; i++)
        {
            var phase = (_now % 0.9) / 0.9 * Math.PI * 2 + i * Math.PI * 2 / 3;
            var point = new Point(center.X + (i - 1) * 6, center.Y + Math.Sin(phase) * 3);
            context.DrawEllipse(brush, null, point, 2.2, 2.2);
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
            figure.ArcTo(PointOn(center, radius, start + 1.4), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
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
        var transform = Matrix.CreateTranslation(-bounds.Center.X, -bounds.Center.Y)
            * Matrix.CreateScale(scale, scale)
            * Matrix.CreateTranslation(center.X, center.Y);
        using (context.PushTransform(transform))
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

    private static double Spring(double current, double target, double stiffness, double damping)
    {
        var step = 1 - Math.Exp(-stiffness / Math.Max(1, damping) / 16d);
        return current + (target - current) * Math.Clamp(step, 0.05, 0.4);
    }

    private static double Offset(double until, double seconds, Func<double, double> shape)
    {
        var start = until - 0.4;
        if (seconds < start || seconds > until)
        {
            return 0;
        }

        return shape((seconds - start) / 0.4);
    }

    private static Color ColorOf(AppState state, ShellViewModel? vm)
    {
        if (state == AppState.Warming)
        {
            return Color.Parse("#C4A35A");
        }

        if (vm?.IsSpeaking == true)
        {
            return Color.Parse("#1F6B4A");
        }

        return state switch
        {
            AppState.Degraded or AppState.Faulted => Color.Parse("#DC3535"),
            AppState.Transcribing or AppState.Polishing or AppState.Injecting => Color.Parse("#3D6B99"),
            _ => Color.Parse("#1F6B4A"),
        };
    }

    private static Geometry? IconOf(AppState state, ShellViewModel? vm)
    {
        if (state == AppState.Warming)
        {
            return ArcIcons.LoaderCircle;
        }

        if (vm?.IsSpeaking == true)
        {
            return ArcIcons.Activity;
        }

        return state switch
        {
            AppState.Degraded or AppState.Faulted => ArcIcons.TriangleAlert,
            _ => ArcIcons.Mic,
        };
    }
}
