using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.ViewModels;

namespace Netor.Sayinput.Desktop.Views;

public partial class PanelWindow : Window
{
    private readonly DispatcherTimer _pulse = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DateTime _started = DateTime.UtcNow;
    private int _pulses;

    public PanelWindow()
    {
        InitializeComponent();
        _pulse.Tick += (_, _) => Pulse();
        Opened += (_, _) => WindowChrome.ApplyFloating(this);
        DoubleTapped += (_, _) =>
        {
            if (DataContext is ShellViewModel viewModel)
            {
                viewModel.BeginEditCommand.Execute(null);
            }
        };
        KeyDown += OnKeyDown;
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ShellViewModel viewModel)
            {
                viewModel.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(ShellViewModel.IsLowConfidence) && viewModel.IsLowConfidence)
                    {
                        _pulses = 0;
                        _pulse.Start();
                    }
                };
            }
        };
    }

    private void Pulse()
    {
        var seconds = (DateTime.UtcNow - _started).TotalSeconds;
        var alpha = (byte)(80 + 120 * Math.Abs(Math.Sin(seconds * Math.PI * 2 / 0.6)));
        FrozenBox.BorderBrush = new SolidColorBrush(Color.FromArgb(alpha, 220, 53, 53));
        _pulses++;
        if (_pulses > 75)
        {
            _pulse.Stop();
            FrozenBox.BorderBrush = Brushes.Transparent;
        }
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
}
