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
        string historyDirectory)
    {
        _machine = machine;
        _buffer = buffer;
        _ingress = ingress;
        _clipboard = clipboard;
        _settings = settings;
        Settings = settingsViewModel;
        _historyDirectory = historyDirectory;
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

    public bool IsCapturing => _speaking
        || _status == AppState.Transcribing
        || IsVoiceWakeListening;


    public bool IsDegraded => _status is AppState.Degraded or AppState.Faulted;

    public int WarmupSeconds => _warmupSeconds;

    public double Level => _level;

    public string Frozen => _frozen;

    public string CleanText => _clean;

    public string RawPreview => _raw;

    public bool IsLowConfidence => _lowConfidence;

    public bool HasPanelContent =>
        !string.IsNullOrWhiteSpace(_frozen) || !string.IsNullOrWhiteSpace(_clean) || !string.IsNullOrWhiteSpace(_raw) || IsCapturing;



    private bool IsVoiceWakeListening =>
        _status == AppState.Listening && Settings.Current.InputMode == InputMode.VoiceWake;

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
            OnPropertyChanged(nameof(HasPanelContent));
            OnPropertyChanged(nameof(CharCount));
        }

        SetIf(ref _deliveryHint, panel.IsEmpty ? string.Empty : ShellPages.OutputHint(snapshot.OutputFailure), nameof(DeliveryHint));
        Motion.Observe(_status, HasPanelContent, _editing, snapshot.Warning);
    }

    private void RequestSend()
    {
        var enter = Settings.Draft.OutputAutoEnter;
        _ingress.TryPost(new SendRequestedEvent(enter, SendSource.PanelButton, Guid.NewGuid().ToString("N")));
    }

    private void Clear() => _buffer.Clear();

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

    private void RequestSleep()
    {
        if (_machine.Current.Status == AppState.Listening)
        {
            _ingress.TryPost(new IdleTimeoutEvent("tray"));
        }
    }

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
