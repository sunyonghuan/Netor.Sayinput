using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.ViewModels;

public sealed partial class ShellViewModel
{
    private bool _panelDismissed;
    private bool _captureLatched;
    private bool _voiceAwakeLatched;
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

    /// <summary>
    /// 关闭自动粘贴时的常驻说明：只在缓冲有内容时显示。
    /// <para>
    /// 以前这里还兼一句「在等语音」的空态提示（<c>PanelEmptyHint</c>）。
    /// 那句已删掉：唤醒或按下时面板应以一块空玻璃弹出，
    /// 进入交互态的反馈由胶囊动效与玻璃本身给出，不写文字。
    /// </para>
    /// </summary>
    public bool ShowPasteHint => HasPanelContent && !Settings.Draft.Paste;


    /// <summary>
    /// 本轮是否已经产出过终稿（定稿或手改稿），并且文字仍在缓冲里。
    /// <para>
    /// 这是「整理完成 · 待发送」的唯一标志。不能拿 <see cref="HasPanelContent"/> 代替：
    /// 转写刚结束、还没整理的那一段，状态同样是 Listening、缓冲里也确实有字，
    /// 但那时给出「发送」等于让用户发出口语原文。
    /// </para>
    /// <para>
    /// 定稿与手改稿都算终稿：<see cref="TextBufferService"/> 整理成功写 <c>_frozen</c>、
    /// 手改提交写 <c>_clean</c>，两者都清空未整理的 <c>_raw</c>。<c>polish.enabled=false</c>
    /// 时原文会被原样写进 <c>_frozen</c>，所以关闭整理同样能正常得到待发送态。
    /// </para>
    /// </summary>
    public bool HasFinalText =>
        !string.IsNullOrWhiteSpace(_frozen) || !string.IsNullOrWhiteSpace(_clean);

    /// <summary>
    /// 是否显示底部动作区（发送 / 整理 / 清空 / 复制）。
    /// <para>
    /// 判据按原型 <c>胶囊与面板动效.html</c> 的「待发送」态：这一轮整理已经产出终稿、
    /// 文字还在缓冲里，且不在采集与处理中。
    /// 说话、转写、整理、回填这四个进行中的状态都没有按钮——
    /// 那时按钮点了也没意义（文本还在变），而且横隔条会跟着常驻，把面板撑高。
    /// </para>
    /// <para>
    /// 发送失败 / 复制降级也一样：事务结束、缓冲里仍有终稿，才重新给出按钮。
    /// 失败时原型不是这四个按钮，而是「复制 / 收起」两个降级按钮——
    /// 那一条由 <see cref="ShowCopyFallback"/> 给出，两者不会同时为真。
    /// </para>
    /// </summary>
    public bool ShowPanelActions =>
        !ShowCopyFallback &&
        PanelActions.ShouldShow(HasPanelContent, IsEditing, _status, _speaking, HasFinalText);

    /// <summary>
    /// 发送失败后的降级动作区：只剩「复制 / 收起」。
    /// <para>
    /// 判定依据是「这一轮已经试过投递、而且没成」——<c>OutputFailure</c> 非空且不在处理中。
    /// 原型把失败单列成一个 err 形态，就是要与待发送区分开：
    /// 那四个主按钮里「发送」刚失败过，再给一次只会让用户反复撞同一个错。
    /// </para>
    /// </summary>
    public bool ShowCopyFallback =>
        HasPanelContent && !IsEditing && !_speaking && !IsProcessing && HasOutputFailure;


    /// <summary>
    /// 正在处理这一轮（转写 / 整理 / 回填）。这三个状态下缓冲内容还在变，
    /// 不能给「发送」「整理」按钮；采集中的聆听（<see cref="IsSpeaking"/>）同理。
    /// </summary>
    public bool IsProcessing => PanelActions.IsProcessing(_status);
    /// <summary>
    /// 面板是否应当显示。认「缓冲里确实有字」「正在采集一次」「有转写失败提示」
    /// 与「刚被语音唤醒」（<see cref="IsVoiceAwake"/>）。
    /// <para>
    /// 「已唤醒」必须算进来：语音唤醒模式下没有 PTT 按下动作，用户说完唤醒词
    /// 若面板不弹，屏幕上只有胶囊换个形态，得不到「可以说话了」的确认。
    /// 它不是一个常驻态：等唤醒词是 <c>Sleeping</c>，<c>Listening</c> 从唤醒开始，
    /// 空闲超时或一次处理结束后就回到 <c>Sleeping</c>，面板随之收起。
    /// </para>
    /// </summary>
    public bool IsPanelVisible =>
        PanelVisibility.ShouldShowPanel(
            Settings.Draft.PanelEnabled,
            _panelDismissed,
            HasPanelContent,
            IsCapturing,
            HasTranscriptionHint,
            IsVoiceAwake);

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

    /// <summary>
    /// 按上升沿 / 下降沿通知「已唤醒」，同时刷新面板显隐。
    /// <para>
    /// 不能只在状态变化时通知：<see cref="IsVoiceAwake"/> 还依赖 <c>_speaking</c>，
    /// 唤醒后用户一开口它就变成 false，而状态还是 Listening、状态位不会变。
    /// 只跟状态走的话，面板会在说完第一句后仍按「已唤醒」留着。
    /// </para>
    /// </summary>
    private void SyncVoiceAwake()
    {
        var awake = IsVoiceAwake;
        if (awake == _voiceAwakeLatched)
        {
            return;
        }

        _voiceAwakeLatched = awake;
        OnPropertyChanged(nameof(IsVoiceAwake));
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
        // 新的失败原因必须看得见：用户可能刚收起了面板。
        if (_panelDismissed && failure.Length > 0)
        {
            _panelDismissed = false;
            OnPropertyChanged(nameof(IsPanelVisible));
        }
    }
}
