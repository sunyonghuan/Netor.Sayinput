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
    private Point? _dragOrigin;
    private PixelPoint? _windowOrigin;
    private bool _moved;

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

    private void OnTick()
    {
        if (DataContext is not ShellViewModel viewModel)
        {
            return;
        }

        viewModel.Tick();
        var reduce = viewModel.Settings.Draft.PanelFontPx == "reduce";
        Capsule.Apply(viewModel, reduce);
        Capsule.Advance((DateTime.UtcNow - _started).TotalSeconds);
        IsVisible = viewModel.Settings.Draft.OverlayEnabled;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _dragOrigin = e.GetPosition(this);
        _windowOrigin = Position;
        _moved = false;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragOrigin is not { } origin || _windowOrigin is not { } windowOrigin)
        {
            return;
        }

        var point = e.GetPosition(this);
        var dx = (int)(point.X - origin.X);
        var dy = (int)(point.Y - origin.Y);
        if (Math.Abs(dx) + Math.Abs(dy) < 4)
        {
            return;
        }

        _moved = true;
        Position = new PixelPoint(windowOrigin.X + dx, windowOrigin.Y + dy);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        _dragOrigin = null;
        if (!_moved && DataContext is ShellViewModel viewModel)
        {
            viewModel.OpenMainCommand.Execute(null);
        }
        else if (_moved)
        {
            DragFinished?.Invoke(this, EventArgs.Empty);
        }
    }
}
