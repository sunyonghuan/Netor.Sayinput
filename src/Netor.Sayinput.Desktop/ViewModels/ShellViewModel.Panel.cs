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
    private string _previewText = string.Empty;
    private bool _previewing;
    private long _previewAt;

    /// <summary>草稿上屏的最小间隔。低于它就让位给下一帧，见 <see cref="SyncPreview"/>。</summary>
    private const int PreviewThrottleMs = 60;


    /// <summary>
    /// 未定稿草稿（覆盖式）。与 <see cref="RawPreview"/> 严格分开：它不进缓冲，也不是结果。
    /// <para>
    /// 建议每 60 ms 至多刷一次：供应商快照 40 ms 就跑一条，每帧都重排版面会让行高与
    /// 自动换行处持续抳动，观感比慢半个字瘴得多。
    /// </para>
    /// </summary>
    public string PreviewText => _previewText;

    /// <summary>是否正在出声。预览层的显隐只看它，不看长度（空草稿时玻璃不能脉动）。</summary>
    public bool IsPreviewing => _previewing;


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

    /// <summary>
    /// 跟踪助手通话的进入 / 退出：只在值变化时通知，避免每个 Tick 都广播。
    /// <para>
    /// 通话期间主状态机一直是 <c>Sleeping</c>，状态位不会动，所以不能指望状态变化那段来刷新。
    /// 这里只负责 <see cref="IsAssistantCallActive"/> 自己的沿；<see cref="IsVoiceAwake"/> 已把它算进去，
    /// 其上升 / 下降沿统一交给紧随其后执行的 <see cref="SyncVoiceAwake"/>，同一个边沿只通知一次。
    /// </para>
    /// </summary>
    private void SyncAssistantCall()
    {
        if (!SetIf(ref _assistantCallActive, IsAssistantCallActive, nameof(IsAssistantCallActive)))
        {
            return;
        }

        // 下降沿（挂断 / 收尾）：上一轮回复不能继续挂在玻璃里。
        if (!_assistantCallActive)
        {
            SyncAssistantCaptionExit();
        }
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

    /// <summary>
    /// 把域层的未定稿草稿同步到 <see cref="PreviewText"/>，按 60 ms 节流取最新快照、丢弃中间态。
    /// <para>
    /// 节流的是<b>写入</b>而不是<b>取值</b>：面板每帧仍然读一次快照，但只有越过间隔才通知界面，
    /// 否则 40 ms 一条快照会让自动换行处持续抳动。
    /// </para>
    /// <para>
    /// 结束预览不节流：那一帧必须立刻让预览层退场，否则会看到「定稿已上屏、草稿还挂在下面」的重复文字。
    /// </para>
    /// </summary>
    private void SyncPreview(PanelSnapshot panel)
    {
        // 助手通话期间草稿层让给 AI 回复字幕：它同样是「覆盖式、不可编辑、不进缓冲」的快照，
        // 语义与听写草稿一致，复用同一控件不必给面板再加一层文字。
        // 听写与助手通话不会同时进行（PTT 会先抢占结束通话），所以这里只需二选一。
        if (SyncAssistantCaptionPreview())
        {
            return;
        }

        if (!_previewing && !panel.IsPreviewing)
        {
            return;
        }

        if (!panel.IsPreviewing)
        {
            _previewing = false;
            _previewText = string.Empty;
            _previewAt = 0;
            OnPropertyChanged(nameof(IsPreviewing));
            OnPropertyChanged(nameof(PreviewText));
            OnPropertyChanged(nameof(IsPanelVisible));
            return;
        }

        // 窗口内的更新直接丢弃：下一帧（16 ms 后）会拿当时的最新快照补上，
        // 不需要缓存中间态——供应商给的就是覆盖式快照。
        var now = Environment.TickCount64;
        if (_previewing && now - _previewAt < PreviewThrottleMs)
        {
            return;
        }

        // 草稿只保留末尾若干字：它是覆盖式快照，越说越长，而面板正文高度有上限且草稿不可滚动回读。
        var text = PanelPreviewText.Tail(panel.PreviewText);
        var textChanged = SetField(ref _previewText, text, nameof(PreviewText));
        var wasPreviewing = _previewing;
        _previewing = true;
        _previewAt = now;
        if (!wasPreviewing)
        {
            OnPropertyChanged(nameof(IsPreviewing));
            OnPropertyChanged(nameof(IsPanelVisible));
        }

        if (textChanged)
        {
            // 预览也会撑高面板，尺寸变了定位得重算。
            OnPropertyChanged(nameof(IsPanelVisible));
        }
    }

    /// <summary>
    /// 助手字幕上屏到草稿层；返回 true 表示本帧由助手通话接管草稿层（即使暂时还没有字幕）。
    /// 与听写草稿同样裁尾：回复可能很长，面板正文有高度上限且草稿不可滚动回读。
    /// </summary>
    private bool SyncAssistantCaptionPreview()
    {
        if (!IsAssistantCallActive)
        {
            return false;
        }

        var captioning = IsAssistantCaptionVisible;
        var text = captioning ? PanelPreviewText.Tail(AssistantCaptionText) : string.Empty;
        var textChanged = SetField(ref _previewText, text, nameof(PreviewText));
        var wasPreviewing = _previewing;
        _previewing = captioning;
        _previewAt = Environment.TickCount64;
        if (wasPreviewing != captioning)
        {
            OnPropertyChanged(nameof(IsPreviewing));
            OnPropertyChanged(nameof(IsPanelVisible));
        }
        else if (textChanged)
        {
            // 字幕变长也会撑高面板，尺寸变了定位得重算。
            OnPropertyChanged(nameof(IsPanelVisible));
        }

        return true;
    }
}
