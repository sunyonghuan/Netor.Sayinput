using Netor.Sayinput.Desktop.Dialogs;
using Netor.Sayinput.Desktop.Mvvm;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>首启引导浮在主窗口上，不另开窗口。</summary>
public sealed class FirstRunPresenter : Bindable
{
    private bool _visible;
    private FirstRunGuide _guide = new(() => { });

    public bool IsVisible => _visible;

    public FirstRunGuide Guide => _guide;

    public void Open()
    {
        _guide = new FirstRunGuide(Hide, MicrophonePrivacy.TryOpen);
        OnPropertyChanged(nameof(Guide));
        SetField(ref _visible, true, nameof(IsVisible));
    }

    private void Hide()
    {
        if (!SetField(ref _visible, false, nameof(IsVisible)))
        {
            _visible = false;
            OnPropertyChanged(nameof(IsVisible));
        }
    }
}
