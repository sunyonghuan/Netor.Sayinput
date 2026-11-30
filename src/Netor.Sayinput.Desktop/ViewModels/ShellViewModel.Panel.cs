using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.ViewModels;

public sealed partial class ShellViewModel
{
    public string PanelStatus => _status switch
    {
        AppState.Listening => ShellPages.SpeakingPanelStatus,
        AppState.Transcribing => ShellPages.TranscribingPanelStatus,
        AppState.Polishing => ShellPages.PolishingPanelStatus,
        AppState.Injecting => ShellPages.InjectingPanelStatus,
        _ => ShellPages.Panel(false, HasPanelContent),
    };

    public string PanelTextBrush => _status is AppState.Polishing or AppState.Injecting ? Chrome.FrozenBrush : Chrome.RawBrush;
}
