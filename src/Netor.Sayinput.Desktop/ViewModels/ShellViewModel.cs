using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Desktop.History;
using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.ViewModels;

public sealed class ShellViewModel : Bindable
{
    private readonly AppStateMachine _machine;
    private readonly ITextBufferService _buffer;
    private readonly IPipelineEventIngress _ingress;
    private readonly IClipboardService _clipboard;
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
        SettingsViewModel settings,
        string historyDirectory)
    {
        _machine = machine;
        _buffer = buffer;
        _ingress = ingress;
        _clipboard = clipboard;
        Settings = settings;
        _historyDirectory = historyDirectory;
        _historyDays = HistoryIndex.Load(historyDirectory, "");
        OpenMainCommand = new RelayCommand(() => OpenMainRequested?.Invoke(this, EventArgs.Empty));
        SendCommand = new RelayCommand(RequestSend);
        PolishCommand = new RelayCommand(RequestPolish);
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
    }
    public event EventHandler? OpenMainRequested;

    public event EventHandler? QuitRequested;

    public SettingsViewModel Settings { get; }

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
            OnPropertyChanged(nameof(ShowAbout));
            OnPropertyChanged(nameof(PageTitle));
            OnPropertyChanged(nameof(PageHint));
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
    public bool ShowAbout => _navIndex == 11;

    public string PageTitle => _navIndex switch
    {
        0 => "输入",
        1 => "音频",
        2 => "整理",
        3 => "输出",
        4 => "播报",
        5 => "热词",
        6 => "提醒",
        7 => "界面",
        8 => "系统",
        9 => "运行环境",
        10 => "历史",
        _ => "关于",
    };

    public string PageHint => _navIndex switch
    {
        0 => "inputMode、ptt.*、wake.*、audio.inputDevice",
        1 => "audio.vadThreshold、audio.silenceSeconds、audio.maxSegmentSeconds",
        2 => "polish.enabled、polish.mode、polish.minConfidence",
        3 => "output.simplified、output.paste、output.autoEnter",
        4 => "ttsEnabled、speech.enabled、speech.backend、speech.rate",
        5 => "hotwords.staticFile、hotwords.screenEnabled、hotwords.biasMaxTerms",
        6 => "reminder.idleSeconds",
        7 => "ui.overlayEnabled、ui.overlaySizePx、ui.panelEnabled",
        8 => "autostart、asr.backend、asr.engine",
        9 => "启动自检结果，缺件时相关功能降级",
        10 => "history/typed-YYYY-MM-DD.jsonl",
        _ => "本地语音转写，整理后填入当前输入框",
    };

    public bool IsDark
    {
        get => _dark;
        private set => SetField(ref _dark, value);
    }

    public string ThemeLabel => IsDark ? "深色" : "浅色";

    public string PanelStatus => IsTranscribing ? "正在整理…" : HasPanelContent ? "缓冲" : "";

    public string StatusTip => TrayGlyph.Tip(Status, IsSpeaking, Settings.Draft.InputModeIndex == 1 ? "语音唤醒" : "按住说话");

    public RelayCommand OpenMainCommand { get; }

    public RelayCommand SendCommand { get; }

    public RelayCommand PolishCommand { get; }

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

    public bool IsDegraded => _status is AppState.Degraded or AppState.Faulted;

    public int WarmupSeconds => _warmupSeconds;

    public double Level => _level;

    public string Frozen => _frozen;

    public string CleanText => _clean;

    public string RawPreview => _raw;

    public bool IsLowConfidence => _lowConfidence;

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
            OnPropertyChanged(nameof(IsDegraded));
        }

        SetIf(ref _speaking, snapshot.IsSpeaking, nameof(IsSpeaking));
        SetIf(ref _warmupSeconds, snapshot.WarmupRemainingSeconds, nameof(WarmupSeconds));
        SetIf(ref _level, level, nameof(Level));
        SetIf(ref _runtime, snapshot.Runtime, nameof(Runtime));
        if (_editing)
        {
            return;
        }

        SetIf(ref _frozen, panel.Frozen, nameof(Frozen));
        SetIf(ref _clean, panel.CleanText, nameof(CleanText));
        SetIf(ref _raw, panel.RawPreview, nameof(RawPreview));
        SetIf(ref _lowConfidence, panel.IsLowConfidence, nameof(IsLowConfidence));
        OnPropertyChanged(nameof(HasPanelContent));
        OnPropertyChanged(nameof(CharCount));
    }

    private void RequestSend()
    {
        var enter = Settings.Draft.OutputAutoEnter;
        _ingress.TryPost(new SendRequestedEvent(enter, SendSource.PanelButton, Guid.NewGuid().ToString("N")));
    }

    private void RequestPolish()
    {
        if (!Enum.TryParse<PolishMode>(Settings.Draft.PolishMode, out var mode))
        {
            mode = PolishMode.Light;
        }

        _ = PolishCoreAsync(mode);
    }

    private async Task PolishCoreAsync(PolishMode mode)
    {
        try
        {
            await _buffer.PolishAsync(mode, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception)
        {
            _copyFailed = false;
        }
    }

    private void Clear() => _buffer.Clear();

    private async Task CopyAsync()
    {
        _copyFailed = false;
        OnPropertyChanged(nameof(CopyFailed));
        try
        {
            await _clipboard.SetTextAsync(_buffer.GetFinalText(), CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception)
        {
            _copyFailed = true;
            OnPropertyChanged(nameof(CopyFailed));
        }
    }

    private void BeginEdit()
    {
        if (_editing)
        {
            return;
        }

        if (_buffer.BeginEdit() is not TextBufferEdit edit)
        {
            return;
        }

        _edit = edit;
        _editing = true;
        _editText = _buffer.GetFinalText();
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(EditText));
    }

    private void CommitEdit(bool save)
    {
        if (_edit is null)
        {
            return;
        }

        if (save)
        {
            _edit.Save(_editText);
        }
        else
        {
            _edit.Dispose();
        }

        _edit = null;
        _editing = false;
        OnPropertyChanged(nameof(IsEditing));
    }

    private void CancelEdit() => CommitEdit(false);

    private void RequestSleep() => _ingress.TryPost(new IdleTimeoutEvent("tray"));

    private void ToggleSpeech()
    {
        _speechPaused = !_speechPaused;
        OnPropertyChanged(nameof(SpeechPaused));
    }

    private void RefreshHistory()
    {
        _historyDays = HistoryIndex.Load(_historyDirectory, _historyQuery);
        OnPropertyChanged(nameof(HistoryDays));
        OnPropertyChanged(nameof(HistoryFiles));
    }

    public void NoteTheme(bool dark)
    {
        IsDark = dark;
        OnPropertyChanged(nameof(ThemeLabel));
    }

    private void ToggleTheme()
    {
        ThemeAppearance.Toggle();
        NoteTheme(!IsDark);
    }

    private void SetIf<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        OnPropertyChanged(name);
        if (name is nameof(Status) or nameof(IsSpeaking))
        {
            OnPropertyChanged(nameof(StatusTip));
            OnPropertyChanged(nameof(PanelStatus));
        }
    }
}
