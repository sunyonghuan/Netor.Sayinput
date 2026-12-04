using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.ViewModels;

public sealed partial class ShellViewModel
{
    private bool _panelDismissed;
    private bool _captureLatched;
    private string _transcriptionFailure = string.Empty;
    private string _transcriptionDetail = string.Empty;

    public string PanelStatus => _status switch
    {
        AppState.Listening => ShellPages.SpeakingPanelStatus,
        AppState.Transcribing => ShellPages.TranscribingPanelStatus,
        AppState.Polishing => ShellPages.PolishingPanelStatus,
        AppState.Injecting => ShellPages.InjectingPanelStatus,
        _ => ShellPages.Panel(false, HasPanelContent),
    };

    public string PanelTextBrush => _status is AppState.Polishing or AppState.Injecting ? Chrome.FrozenBrush : Chrome.RawBrush;

    /// <summary>
    /// 面板上的转写失败提示。以前转写失败只进日志，面板就是「有面板、没文字」，
    /// 用户无从判断是没听到、声音太小，还是转写引擎挂了。
    /// </summary>
    public string TranscriptionHint => ShellPages.TranscriptionHint(_transcriptionFailure, _transcriptionDetail);

    public bool HasTranscriptionHint => _transcriptionFailure.Length > 0;

    /// <summary>面板空着时的一句话，告诉用户「在等语音」，而不是让他盯着一个空白窗。</summary>
    public string PanelEmptyHint => ShellPages.PanelEmptyHint(Settings.Draft.Paste);

    public bool ShowPanelEmptyHint => !HasPanelContent && !HasTranscriptionHint && !IsEditing;

    /// <summary>关闭自动粘贴时的常驻说明：只在缓冲有内容时显示，避免和空态提示叠在一起。</summary>
    public bool ShowPasteHint => HasPanelContent && !Settings.Draft.Paste;

    /// <summary>
    /// 面板是否应当显示。只认「缓冲里确实有字」「正在采集一次」「有转写失败提示」，
    /// 不把语音唤醒模式下的 Listening 算进来：那是可以持续几分钟的常驻态，
    /// 算进来会让面板一开机就永久占屏，并把胶囊顶掉（胶囊是打开设置与退出的唯一入口）。
    /// </summary>
    public bool IsPanelVisible =>
        PanelVisibility.ShouldShowPanel(
            Settings.Draft.PanelEnabled,
            _panelDismissed,
            HasPanelContent,
            IsCapturing,
            HasTranscriptionHint);

    /// <summary>收起面板：缓冲不动，只把窗口隐起来，胶囊随之回来，退出入口跟着恢复。</summary>
    public RelayCommand DismissPanelCommand => _dismissPanel ??= new RelayCommand(DismissPanel);

    private RelayCommand? _dismissPanel;

    private void DismissPanel()
    {
        if (_panelDismissed)
        {
            return;
        }

        _panelDismissed = true;
        OnPropertyChanged(nameof(IsPanelVisible));
    }

    /// <summary>
    /// 按电平复位是错的：用户收起面板时 IsCapturing 可能仍为真，下一帧就会把面板弹回来，
    /// 于是「收起」看起来完全没生效。这里改用上升沿。
    /// </summary>
    private void SyncPanelDismiss()
    {
        var capturing = IsCapturing;
        var started = capturing && !_captureLatched;
        _captureLatched = capturing;
        if (!_panelDismissed || !started)
        {
            return;
        }

        _panelDismissed = false;
        OnPropertyChanged(nameof(IsPanelVisible));
    }

    private void SyncTranscriptionHint(AppStateSnapshot snapshot)
    {
        var failure = snapshot.TranscriptionFailure ?? string.Empty;
        var detail = snapshot.TranscriptionFailureDetail ?? string.Empty;
        var changed = SetField(ref _transcriptionFailure, failure, nameof(TranscriptionHint));
        SetField(ref _transcriptionDetail, detail, nameof(TranscriptionHint));
        if (!changed)
        {
            return;
        }

        OnPropertyChanged(nameof(HasTranscriptionHint));
        OnPropertyChanged(nameof(ShowPanelEmptyHint));
        // 新的失败原因必须看得见：用户可能刚收起了面板。
        if (_panelDismissed && failure.Length > 0)
        {
            _panelDismissed = false;
            OnPropertyChanged(nameof(IsPanelVisible));
        }
    }
}
