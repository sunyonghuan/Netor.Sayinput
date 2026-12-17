using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Application.Realtime;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Desktop.History;
using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.ViewModels;

public sealed partial class ShellViewModel : Bindable
{
    private readonly AppStateMachine _machine;
    private readonly ITextBufferService _buffer;
    private readonly IPipelineEventIngress _ingress;
    private readonly IClipboardService _clipboard;
    private readonly IAppSettings _settings;
    private readonly IAssistantWakeHandler? _assistant;
    private readonly ILogger _logger;
    private readonly string _historyDirectory;
    private TextBufferEdit? _edit;
    private AppState _status = AppState.Bootstrapping;
    private bool _speaking;
    private int _warmupSeconds;
    private double _level;
    private string _frozen = "";
    private string _clean = "";
    private string _raw = "";
    private bool _lowConfidence;
    private bool _editing;
    private string _editText = "";
    private bool _copyFailed;
    private bool _speechPaused;
    private RuntimeReport _runtime = RuntimeReport.Ready;
    private string _historyQuery = "";
    private IReadOnlyList<HistoryDay> _historyDays = [];
    private int _navIndex;
    private bool _dark;

    public ShellViewModel(
        AppStateMachine machine,
        ITextBufferService buffer,
        IPipelineEventIngress ingress,
        IClipboardService clipboard,
        IAppSettings settings,
        SettingsViewModel settingsViewModel,
        string historyDirectory,
        IAssistantWakeHandler? assistant = null,
        ILogger<ShellViewModel>? logger = null)
    {
        _machine = machine;
        _buffer = buffer;
        _ingress = ingress;
        _clipboard = clipboard;
        _settings = settings;
        Settings = settingsViewModel;
        _historyDirectory = historyDirectory;
        // 助理通话由 IAssistantWakeHandler 独立管理，主状态机保持 Sleeping；
        // 托盘「立即休眠」要能结束它。可为 null（测试替身 / 无助理模块）。
        _assistant = assistant;
        _logger = logger ?? NullLogger<ShellViewModel>.Instance;
        _historyDays = HistoryIndex.Load(historyDirectory, "");
        OpenMainCommand = new RelayCommand(() => OpenMainRequested?.Invoke(this, EventArgs.Empty));
        SendCommand = new RelayCommand(RequestSend);
        PolishCommand = new AsyncRelayCommand(RequestPolishAsync);
        ClearCommand = new RelayCommand(Clear);
        CopyCommand = new AsyncRelayCommand(CopyAsync);
        BeginEditCommand = new RelayCommand(BeginEdit);
        CommitEditCommand = new RelayCommand(() => CommitEdit(true));
        CancelEditCommand = new RelayCommand(CancelEdit);
        SleepCommand = new RelayCommand(RequestSleep);
        ToggleSpeechCommand = new RelayCommand(ToggleSpeech);
        QuitCommand = new RelayCommand(() => QuitRequested?.Invoke(this, EventArgs.Empty));
        RefreshHistoryCommand = new RelayCommand(RefreshHistory);
        ToggleThemeCommand = new RelayCommand(ToggleTheme);
        Chrome.Apply(false, Settings.Ui);
    }
    public event EventHandler? OpenMainRequested;

    public event EventHandler? QuitRequested;

    public SettingsViewModel Settings { get; }

    public FirstRunPresenter FirstRun { get; } = new();

    public ShellChrome Chrome { get; } = new();

    public ShellMotion Motion { get; } = new();

    public IReadOnlyList<string> HistoryFiles => _historyDays.Select(static day => day.Date).ToArray();

    public IReadOnlyList<HistoryDay> HistoryDays => _historyDays;

    public string HistoryQuery
    {
        get => _historyQuery;
        set
        {
            if (!SetField(ref _historyQuery, value))
            {
                return;
            }

            RefreshHistory();
        }
    }

    public int NavIndex
    {
        get => _navIndex;
        set
        {
            if (!SetField(ref _navIndex, value))
            {
                return;
            }

            OnPropertyChanged(nameof(ShowInput));
            OnPropertyChanged(nameof(ShowAudio));
            OnPropertyChanged(nameof(ShowPolish));
            OnPropertyChanged(nameof(ShowOutput));
            OnPropertyChanged(nameof(ShowSpeech));
            OnPropertyChanged(nameof(ShowHotwords));
            OnPropertyChanged(nameof(ShowReminder));
            OnPropertyChanged(nameof(ShowUi));
            OnPropertyChanged(nameof(ShowSystem));
            OnPropertyChanged(nameof(ShowRuntime));
            OnPropertyChanged(nameof(ShowHistory));
            OnPropertyChanged(nameof(ShowHistoryEmpty));
            OnPropertyChanged(nameof(ShowAbout));
            OnPropertyChanged(nameof(PageTitle));
            OnPropertyChanged(nameof(PageHint));
            OnPropertyChanged(nameof(ShowSaveButton));
        }
    }

    public bool ShowInput => _navIndex == 0;
    public bool ShowAudio => _navIndex == 1;
    public bool ShowPolish => _navIndex == 2;
    public bool ShowOutput => _navIndex == 3;
    public bool ShowSpeech => _navIndex == 4;
    public bool ShowHotwords => _navIndex == 5;
    public bool ShowReminder => _navIndex == 6;
    public bool ShowUi => _navIndex == 7;
    public bool ShowSystem => _navIndex == 8;
    public bool ShowRuntime => _navIndex == 9;
    public bool ShowHistory => _navIndex == 10;

    /// <summary>历史页且没有任何记录：界面上给一句空态说明，不把整页留白。</summary>
    public bool ShowHistoryEmpty => ShowHistory && _historyDays.Count == 0;

    public bool ShowAbout => _navIndex == 11;

    /// <summary>只读页没有可保存内容，隐藏底部保存按钮（运行环境 / 历史 / 关于）。</summary>
    public bool ShowSaveButton => _navIndex <= 8;

    public string PageTitle => ShellPages.Title(_navIndex);

    public string PageHint => ShellPages.Hint(_navIndex);

    public bool IsDark
    {
        get => _dark;
        private set => SetField(ref _dark, value);
    }

    public string ThemeLabel => ShellPages.Theme(IsDark);

    public string StatusTip => TrayGlyph.Tip(Status, IsSpeaking, ShellPages.InputMode(Settings.Draft.InputModeIndex == 1));

    public RelayCommand OpenMainCommand { get; }

    public RelayCommand SendCommand { get; }

    public AsyncRelayCommand PolishCommand { get; }

    public RelayCommand ClearCommand { get; }

    public AsyncRelayCommand CopyCommand { get; }

    public RelayCommand BeginEditCommand { get; }

    public RelayCommand CommitEditCommand { get; }

    public RelayCommand CancelEditCommand { get; }

    public RelayCommand SleepCommand { get; }

    public RelayCommand ToggleSpeechCommand { get; }

    public RelayCommand QuitCommand { get; }

    public RelayCommand RefreshHistoryCommand { get; }

    public RelayCommand ToggleThemeCommand { get; }
    public AppState Status => _status;

    public bool IsIdle => _status is AppState.Sleeping or AppState.Listening;

    public bool IsWarming => _status == AppState.Warming;

    public bool IsSpeaking => _speaking;

    public bool IsTranscribing => _status is AppState.Transcribing or AppState.Polishing or AppState.Injecting;

    public bool IsWorking => _status is AppState.Listening or AppState.Transcribing or AppState.Polishing or AppState.Injecting;

    /// <summary>
    /// 正在进行一次可感知的采集/处理：按下说话、转写、整理、回填。
    /// 不包含「语音唤醒模式下的 Listening」——那是一个可以持续几分钟的常驻态，
    /// 把它算成采集中会让面板从开机起就一直占屏，并把胶囊顶掉（胶囊是打开设置与退出的唯一入口）。
    /// </summary>
    public bool IsCapturing => _speaking || IsTranscribing;

    /// <summary>
    /// 语音唤醒模式下「已唤醒、还没开口」：状态是聆听，但没有在采集。
    /// <para>
    /// 这个区别必须让悬浮层看得见：唤醒前后都画同一个待机胶囊的话，
    /// 用户说完唤醒词之后得不到任何「我在听」的确认，只能干等。
    /// 原型里表达「在听」的就是 <c>listening</c> 形态（话筒 + 圆环脉动 + 外扩光晕），
    /// 这里直接复用它，不新造视觉。
    /// </para>
    /// <para>
    /// 读的是已生效的配置（<c>Settings.Current</c>），不是设置页草稿：
    /// 草稿只是正在编辑的值，拿它判断运行模式会让「刚改成语音唤醒还没重启」时提前变色。
    /// </para>
    /// </summary>
    public bool IsVoiceAwake =>
        PanelVisibility.IsAwake(_status, _speaking, _settings.Current.InputMode, IsAssistantCallActive);

    /// <summary>
    /// 助手通话进行中（连接中 / 通话中 / 打断中）。
    /// <para>
    /// 通话由独立的助手状态机管理，主状态机全程停在 <c>Sleeping</c>；<see cref="Tick"/> 若只看主状态机，
    /// 胶囊就永远等不到通话态。所以单独把它亮成一个可通知属性，变化时沿上升 / 下降沿刷新
    /// <see cref="IsVoiceAwake"/> 与 <see cref="IsPanelVisible"/>，和语音唤醒走同一套通知节奏。
    /// </para>
    /// <para>未注入助理模块时恒为 false，不影响既有语音唤醒与 PTT 路径。</para>
    /// </summary>
    public bool IsAssistantCallActive => _assistant?.IsActive == true;

    private bool _assistantCallActive;

    public bool IsDegraded => _status is AppState.Degraded or AppState.Faulted;

    public int WarmupSeconds => _warmupSeconds;

    public double Level => _level;

    public string Frozen => _frozen;

    public string CleanText => _clean;

    public string RawPreview => _raw;

    public bool IsLowConfidence => _lowConfidence;

    /// <summary>缓冲里确实有字。面板是否显示看 <see cref="IsPanelVisible"/>，不能把「在采集」混进来。</summary>
    public bool HasPanelContent =>
        !string.IsNullOrWhiteSpace(_frozen) || !string.IsNullOrWhiteSpace(_clean) || !string.IsNullOrWhiteSpace(_raw);

    public int CharCount => (_frozen + _clean + _raw).Length;

    public bool IsEditing => _editing;

    public string EditText
    {
        get => _editText;
        set => SetField(ref _editText, value);
    }

    public bool CopyFailed => _copyFailed;

    public bool SpeechPaused => _speechPaused;

    public RuntimeReport Runtime => _runtime;

    public void Tick()
    {
        var snapshot = _machine.Current;
        var panel = _buffer.Snapshot();
        var level = snapshot.Levels.Count == 0 ? 0 : snapshot.Levels.Max();
        if (_status != snapshot.Status)
        {
            _status = snapshot.Status;
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(IsWarming));
            OnPropertyChanged(nameof(IsTranscribing));
            OnPropertyChanged(nameof(IsWorking));
            OnPropertyChanged(nameof(PanelTextBrush));
            OnPropertyChanged(nameof(IsDegraded));
            OnPropertyChanged(nameof(IsCapturing));
            OnPropertyChanged(nameof(PanelStatus));
            OnPropertyChanged(nameof(HasPanelContent));
            OnPropertyChanged(nameof(IsPanelVisible));
            OnPropertyChanged(nameof(ShowPasteHint));
            OnPropertyChanged(nameof(IsProcessing));
            OnPropertyChanged(nameof(ShowPanelActions));
            OnPropertyChanged(nameof(ShowCopyFallback));
        }

        SetIf(ref _speaking, snapshot.IsSpeaking, nameof(IsSpeaking));
        SetIf(ref _warmupSeconds, snapshot.WarmupRemainingSeconds, nameof(WarmupSeconds));
        SetIf(ref _level, level, nameof(Level));
        SetIf(ref _runtime, snapshot.Runtime, nameof(Runtime));
        if (!_editing)
        {
            SetIf(ref _frozen, panel.Frozen, nameof(Frozen));
            SetIf(ref _clean, panel.CleanText, nameof(CleanText));
            SetIf(ref _raw, panel.RawPreview, nameof(RawPreview));
            SetIf(ref _lowConfidence, panel.IsLowConfidence, nameof(IsLowConfidence));
            OnPropertyChanged(nameof(IsPanelVisible));
            OnPropertyChanged(nameof(ShowPasteHint));
            // 终稿进出缓冲会同时改变胶囊形态（待发送）与动作区，两处都得刷。
            // 这段每个 Tick 都跑，所以说话开始 / 结束这种「状态位不变但按钮要变」
            // 也会随下一帧跟上。
            OnPropertyChanged(nameof(HasFinalText));
            OnPropertyChanged(nameof(ShowPanelActions));
            OnPropertyChanged(nameof(ShowCopyFallback));
        }

        SyncTranscriptionHint(snapshot);
        // 字幕快照必须先于 SyncPreview 落到属性上：草稿层在同一个 Tick 里就要读到本帧的字幕，
        // 否则面板文字会比 AssistantCaptionText 晚一帧。
        SyncAssistantCaption();
        SyncPreview(panel);
        SyncAssistantCall();
        SyncVoiceAwake();
        SetIf(ref _deliveryHint, panel.IsEmpty ? string.Empty : ShellPages.OutputHint(snapshot.OutputFailure, snapshot.OutputCopiedToClipboard), nameof(DeliveryHint));
        SyncOverlayCues(snapshot);
        SyncPanelDismiss();
        Motion.Observe(_status, HasPanelContent, _editing, snapshot.Warning);
    }

    /// <summary>
    /// 面板「发送」按钮。缓冲为空时不投递：以前照样投递，InjectAsync 读到空文本只能报
    /// 「找不到目标输入框」，与真实原因无关，用户会被引去查焦点。
    /// </summary>
    private void RequestSend()
    {
        if (_buffer.GetFinalText().Length == 0)
        {
            return;
        }

        var enter = Settings.Draft.OutputAutoEnter;
        _ingress.TryPost(new SendRequestedEvent(enter, SendSource.PanelButton, Guid.NewGuid().ToString("N")));
    }

    private void Clear() => _buffer.Clear();


    private async void ToggleSpeech()
    {
        var current = Settings.Current;
        var next = current with { TtsEnabled = !current.TtsEnabled };
        try
        {
            await Settings.SaveOptionsAsync(next, CancellationToken.None).ConfigureAwait(true);
            _speechPaused = !next.TtsEnabled;
            OnPropertyChanged(nameof(SpeechPaused));
        }
        catch (Exception)
        {
            // 保存失败时保持现状。
        }
    }
    private void RefreshHistory()
    {
        _historyDays = HistoryIndex.Load(_historyDirectory, _historyQuery);
        OnPropertyChanged(nameof(HistoryDays));
        OnPropertyChanged(nameof(HistoryFiles));
        OnPropertyChanged(nameof(ShowHistoryEmpty));
    }

    public void NoteTheme(bool dark)
    {
        IsDark = dark;
        OnPropertyChanged(nameof(ThemeLabel));
        Chrome.Apply(dark, Settings.Ui);
        OnPropertyChanged(nameof(PanelTextBrush));
    }

    private void ToggleTheme()
    {
        ThemeAppearance.Toggle();
        NoteTheme(!IsDark);
    }

    /// <summary>值变了才通知，并返回是否真变：降级动作区靠它决定要不要额外刷一次。</summary>
    private bool SetIf<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        if (name is nameof(Status) or nameof(IsSpeaking))
        {
            OnPropertyChanged(nameof(StatusTip));
            OnPropertyChanged(nameof(PanelStatus));
        }

        return true;
    }
}
