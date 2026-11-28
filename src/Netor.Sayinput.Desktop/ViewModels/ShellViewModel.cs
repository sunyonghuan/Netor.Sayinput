using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Desktop.History;
using Netor.Sayinput.Desktop.Mvvm;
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
        HistoryFiles = HistoryIndex.List(historyDirectory);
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
    }

    public event EventHandler? OpenMainRequested;

    public event EventHandler? QuitRequested;

    public SettingsViewModel Settings { get; }

    public IReadOnlyList<string> HistoryFiles { get; }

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

    private void SetIf<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        OnPropertyChanged(name);
    }
}
