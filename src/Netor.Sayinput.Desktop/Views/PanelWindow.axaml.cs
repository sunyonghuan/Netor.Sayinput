using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.ViewModels;

namespace Netor.Sayinput.Desktop.Views;

public partial class PanelWindow : Window
{
    private readonly ScaleTransform _glassScale = new();
    private bool _dragging;
    private bool _showing;
    private bool _lowArmed;
    private double _opacity;
    private double _scale = 1;
    private double _lineOffset;
    private double _lineOpacity = 1;
    private double _frozenOpacity = 1;
    private double _lastSeconds;
    private double _pulseStart;
    private int _rawLength;
    private string _frozen = "";

    public PanelWindow()
    {
        InitializeComponent();
        Glass.RenderTransform = _glassScale;
        Opened += (_, _) => WindowChrome.ApplyFloating(this);
        DoubleTapped += (_, _) =>
        {
            if (DataContext is ShellViewModel viewModel)
            {
                viewModel.BeginEditCommand.Execute(null);
            }
        };
        KeyDown += OnKeyDown;
    }

    public bool HasCustomPosition { get; private set; }


    public bool IsDragging => _dragging;

    public void ClearCustomPosition() => HasCustomPosition = false;

    public void Advance(ShellViewModel viewModel, bool reduceMotion, double seconds)
    {
        var dt = Math.Clamp(seconds - _lastSeconds, 0, 0.05);
        _lastSeconds = seconds;
        var show = viewModel.Settings.Draft.PanelEnabled && (viewModel.HasPanelContent || viewModel.IsCapturing);
        if (!show)
        {
            HasCustomPosition = false;
        }

        if (reduceMotion)
        {
            _opacity = show ? 1 : 0;
            _scale = 1;
            IsVisible = show;
            Opacity = _opacity;
            _glassScale.ScaleX = 1;
            _glassScale.ScaleY = 1;
            _showing = show;
            PaintConfidence(viewModel, seconds, snap: true);
            return;
        }

        if (show && !_showing)
        {
            _opacity = 0;
            _scale = 0.94;
            IsVisible = true;
        }

        _showing = show;
        if (show)
        {
            _opacity = Spring(_opacity, 1, 320, 28);
            _scale = Spring(_scale, 1, 320, 28);
        }
        else
        {
            _opacity = Math.Max(0, _opacity - dt / 0.2);
            if (_opacity <= 0.02)
            {
                IsVisible = false;
            }
        }

        Opacity = _opacity;
        _glassScale.ScaleX = _scale;
        _glassScale.ScaleY = _scale;
        AnimateLines(viewModel, dt);
        PaintConfidence(viewModel, seconds, snap: false);
    }

    private void AnimateLines(ShellViewModel viewModel, double dt)
    {
        if (viewModel.RawPreview.Length > _rawLength)
        {
            _lineOffset = 6;
            _lineOpacity = 0;
        }

        _rawLength = viewModel.RawPreview.Length;
        _lineOffset = Spring(_lineOffset, 0, 420, 28);
        _lineOpacity = Math.Min(1, _lineOpacity + dt / 0.15);
        RawText.Opacity = _lineOpacity;
        RawText.Margin = new Thickness(0, _lineOffset, 0, 0);

        if (!string.Equals(_frozen, viewModel.Frozen, StringComparison.Ordinal))
        {
            _frozen = viewModel.Frozen;
            _frozenOpacity = 0;
        }

        _frozenOpacity = Math.Min(1, _frozenOpacity + dt / 0.22);
        FrozenText.Opacity = _frozenOpacity;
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
        byte alpha = 180;
        if (!snap && elapsed <= 0.6)
        {
            var wave = Math.Abs(Math.Sin(elapsed / 0.6 * Math.PI * 2));
            alpha = (byte)(40 + 180 * wave);
        }

        FrozenBox.BorderBrush = new SolidColorBrush(Color.FromArgb(alpha, 220, 53, 53));
    }

    private static double Spring(double current, double target, double stiffness, double damping)
    {
        var step = 1 - Math.Exp(-stiffness / Math.Max(1, damping) / 16d);
        return current + (target - current) * Math.Clamp(step, 0.05, 0.4);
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

        if (Math.Abs(Position.X - before.X) + Math.Abs(Position.Y - before.Y) >= 4)
        {
            HasCustomPosition = true;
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
