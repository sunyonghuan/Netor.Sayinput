using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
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
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => OnTick();
        Opened += (_, _) =>
        {
            WindowChrome.ApplyFloating(this);
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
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
            IsVisible = viewModel.Settings.Draft.OverlayEnabled;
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
        if (!moved && DataContext is ShellViewModel viewModel)
        {
            viewModel.OpenMainCommand.Execute(null);
        }
        else if (moved)
        {
            DragFinished?.Invoke(this, EventArgs.Empty);
        }
    }
}
