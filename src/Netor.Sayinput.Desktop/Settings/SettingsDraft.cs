using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>
/// 设置页上的可编辑草稿。保存时覆盖 05 §7 列出的键，其余字段从当前配置原样带回。
/// </summary>
public sealed partial class SettingsDraft : Bindable
{
    private int _inputModeIndex;
    private string _pttKeysText = "";
    private double _prerollMs = 300;
    private double _releaseGraceMs = 150;
    private double _minSeconds = 0.35;
    private bool _pttAutoEnter = true;
    private bool _keepModel = true;
    private bool _keepStream = true;
    private bool _suppressWindowsKey;
    private string _sendWordsText = string.Empty;
    private string _clearWordsText = string.Empty;
    private string _undoWordsText = string.Empty;
    private string _backspaceWordsText = string.Empty;
    private string _cancelSessionWordsText = "";
    private string _wakeWordsText = "";
    private double _wakeThreshold = 0.12;
    private double _sleepAfterSeconds = 300;
    private string _inputDevice = "";
    private double _vadThreshold = 0.25;
    private double _silenceSeconds = 0.5;
    private double _maxSegmentSeconds = 15;
    private bool _polishEnabled = true;
    private string _polishMode = "Light";
    private double _polishMinConfidence = 0.6;

    private bool _simplified = true;
    private bool _paste = true;
    private bool _outputAutoEnter;
    private string _targetWindowTitle = "";
    private string _targetInputName = "";
    private bool _ttsEnabled = true;
    private bool _speechEnabled = true;
    private string _speechBackend = "Auto";
    private string _speechApiKey = "";
    private double _speechRate = 1;
    private string _staticFile = "terms.txt";
    private bool _screenEnabled = true;
    private double _biasMaxTerms = 150;
    private double _idleSeconds = 60;
    private bool _overlayEnabled = true;
    private double _overlaySizePx = 36;
    private bool _panelEnabled = true;
    private double _panelMaxHeight = 240;
    private string _panelFontPx = "";
    private string _reduceMotion = "System";
    private bool _autostart;
    private ComputeBackend _asrBackend = ComputeBackend.Auto;
    private AsrEngineKind _asrEngine = AsrEngineKind.InProcess;
    private string _asrDeviceId = "";
    private double _asrCpuThreads;
    private string _staticTermsText = "";
    private string _staticTermsOriginal = "";

    public int InputModeIndex
    {
        get => _inputModeIndex;
        set
        {
            if (SetField(ref _inputModeIndex, value))
            {
                OnPropertyChanged(nameof(IsPushToTalk));
                OnPropertyChanged(nameof(IsVoiceWake));
            }
        }
    }

    public bool IsPushToTalk => _inputModeIndex == 0;

    public bool IsVoiceWake => _inputModeIndex == 1;
    public string PttKeysText { get => _pttKeysText; set => SetField(ref _pttKeysText, value); }
    public double PrerollMs { get => _prerollMs; set => SetField(ref _prerollMs, value); }
    public double ReleaseGraceMs { get => _releaseGraceMs; set => SetField(ref _releaseGraceMs, value); }
    public double MinSeconds { get => _minSeconds; set => SetField(ref _minSeconds, value); }
    public bool PttAutoEnter { get => _pttAutoEnter; set => SetField(ref _pttAutoEnter, value); }
    public bool KeepModel { get => _keepModel; set => SetField(ref _keepModel, value); }
    public bool KeepStream { get => _keepStream; set => SetField(ref _keepStream, value); }
    public bool SuppressWindowsKey { get => _suppressWindowsKey; set => SetField(ref _suppressWindowsKey, value); }
    public string SendWordsText { get => _sendWordsText; set => SetField(ref _sendWordsText, value); }
    public string ClearWordsText { get => _clearWordsText; set => SetField(ref _clearWordsText, value); }
    public string UndoWordsText { get => _undoWordsText; set => SetField(ref _undoWordsText, value); }
    public string BackspaceWordsText { get => _backspaceWordsText; set => SetField(ref _backspaceWordsText, value); }
    public string CancelSessionWordsText { get => _cancelSessionWordsText; set => SetField(ref _cancelSessionWordsText, value); }
    public string WakeWordsText { get => _wakeWordsText; set => SetField(ref _wakeWordsText, value); }
    public double WakeThreshold { get => _wakeThreshold; set => SetField(ref _wakeThreshold, value); }
    public double SleepAfterSeconds { get => _sleepAfterSeconds; set => SetField(ref _sleepAfterSeconds, value); }
    public string InputDevice { get => _inputDevice; set => SetField(ref _inputDevice, value); }
    public double VadThreshold { get => _vadThreshold; set => SetField(ref _vadThreshold, value); }
    public double SilenceSeconds { get => _silenceSeconds; set => SetField(ref _silenceSeconds, value); }
    public double MaxSegmentSeconds { get => _maxSegmentSeconds; set => SetField(ref _maxSegmentSeconds, value); }
    public string PolishMode
    {
        get => _polishMode;
        set
        {
            if (SetField(ref _polishMode, value))
            {
                OnPropertyChanged(nameof(IsPolishLight));
                OnPropertyChanged(nameof(IsPolishDeep));
                OnPropertyChanged(nameof(IsPolishMail));
                OnPropertyChanged(nameof(IsPolishGenZ));
                OnPropertyChanged(nameof(IsPolishTech));
                OnPropertyChanged(nameof(IsPolishSpec));
                OnPropertyChanged(nameof(IsPolishReview));
            }
        }
    }

    public bool IsPolishLight => _polishMode == "Light";

    public bool IsPolishDeep => _polishMode == "Deep";

    public bool IsPolishMail => _polishMode == "Mail";

    public bool IsPolishGenZ => _polishMode == "GenZ";

    public bool IsPolishTech => _polishMode == "Tech";

    public bool IsPolishSpec => _polishMode == "Spec";

    public bool IsPolishReview => _polishMode == "Review";

    public bool PolishEnabled { get => _polishEnabled; set => SetField(ref _polishEnabled, value); }

    public double PolishMinConfidence { get => _polishMinConfidence; set => SetField(ref _polishMinConfidence, value); }

    public bool Paste { get => _paste; set => SetField(ref _paste, value); }
    public bool Simplified { get => _simplified; set => SetField(ref _simplified, value); }
    public bool OutputAutoEnter { get => _outputAutoEnter; set => SetField(ref _outputAutoEnter, value); }
    public string TargetWindowTitle { get => _targetWindowTitle; set => SetField(ref _targetWindowTitle, value); }
    public string TargetInputName { get => _targetInputName; set => SetField(ref _targetInputName, value); }
    public bool TtsEnabled { get => _ttsEnabled; set => SetField(ref _ttsEnabled, value); }
    public bool SpeechEnabled { get => _speechEnabled; set => SetField(ref _speechEnabled, value); }
    public string SpeechBackend { get => _speechBackend; set => SetField(ref _speechBackend, value); }
    public string SpeechApiKey { get => _speechApiKey; set => SetField(ref _speechApiKey, value); }
    public double SpeechRate { get => _speechRate; set => SetField(ref _speechRate, value); }
    public string StaticFile { get => _staticFile; set => SetField(ref _staticFile, value); }

    /// <summary>热词编辑框文本，一行一个词。保存时写回 terms.txt。</summary>
    public string StaticTermsText
    {
        get => _staticTermsText;
        set
        {
            if (SetField(ref _staticTermsText, value))
            {
                OnPropertyChanged(nameof(IsStaticTermsDirty));
            }
        }
    }

    /// <summary>编辑框里的文本是否和读到的文件不一致。只有不一致才需要写文件。</summary>
    public bool IsStaticTermsDirty => !string.Equals(_staticTermsText, _staticTermsOriginal, StringComparison.Ordinal);

    /// <summary>载入文件内容后调用，把当前文本视为「已保存」。</summary>
    public void MarkStaticTermsSaved(string? text)
    {
        _staticTermsOriginal = text ?? "";
        StaticTermsText = _staticTermsOriginal;
        OnPropertyChanged(nameof(IsStaticTermsDirty));
    }

    public bool ScreenEnabled { get => _screenEnabled; set => SetField(ref _screenEnabled, value); }
    public double BiasMaxTerms { get => _biasMaxTerms; set => SetField(ref _biasMaxTerms, value); }
    public double IdleSeconds { get => _idleSeconds; set => SetField(ref _idleSeconds, value); }
    public bool OverlayEnabled { get => _overlayEnabled; set => SetField(ref _overlayEnabled, value); }
    public double OverlaySizePx { get => _overlaySizePx; set => SetField(ref _overlaySizePx, value); }
    public bool PanelEnabled { get => _panelEnabled; set => SetField(ref _panelEnabled, value); }
    public double PanelMaxHeight { get => _panelMaxHeight; set => SetField(ref _panelMaxHeight, value); }
    public string PanelFontPx { get => _panelFontPx; set => SetField(ref _panelFontPx, value); }

    public string ReduceMotion { get => _reduceMotion; set => SetField(ref _reduceMotion, value); }

    public bool Autostart { get => _autostart; set => SetField(ref _autostart, value); }

    public ComputeBackend AsrBackend
    {
        get => _asrBackend;
        set
        {
            if (SetField(ref _asrBackend, value))
            {
                AsrDeviceId = "";
                NotifyInferenceMode();
            }
        }
    }

    public AsrEngineKind AsrEngine
    {
        get => _asrEngine;
        set
        {
            if (SetField(ref _asrEngine, value))
            {
                OnPropertyChanged(nameof(IsInProcessInference));
                OnPropertyChanged(nameof(IsProviderInference));
                NotifyInferenceMode();
            }
        }
    }

    public string AsrDeviceId { get => _asrDeviceId; set => SetField(ref _asrDeviceId, value ?? ""); }

    public double AsrCpuThreads
    {
        get => _asrCpuThreads;
        set => SetField(ref _asrCpuThreads, value);
    }

    public bool IsInProcessInference => AsrEngine == AsrEngineKind.InProcess;
    public bool IsCpuInference => IsInProcessInference && AsrBackend == ComputeBackend.Cpu;
    public bool IsGpuInference => IsInProcessInference && AsrBackend is ComputeBackend.Cuda or ComputeBackend.Vulkan;
    public bool IsAutoInference => IsInProcessInference && AsrBackend == ComputeBackend.Auto;

    private void NotifyInferenceMode()
    {
        OnPropertyChanged(nameof(IsCpuInference));
        OnPropertyChanged(nameof(IsGpuInference));
        OnPropertyChanged(nameof(IsAutoInference));
    }

    public static SettingsDraft From(AppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new SettingsDraft
        {
            _inputModeIndex = options.InputMode == InputMode.VoiceWake ? 1 : 0,
            _pttKeysText = HotkeyText.Format(options.Ptt.Keys),
            _prerollMs = options.Ptt.PrerollMs,
            _releaseGraceMs = options.Ptt.ReleaseGraceMs,
            _minSeconds = options.Ptt.MinSeconds,
            _pttAutoEnter = options.Ptt.AutoEnter,
            _keepModel = options.Ptt.KeepModel,
            _keepStream = options.Ptt.KeepStream,
            _suppressWindowsKey = options.Ptt.SuppressWindowsKey,
            _sendWordsText = string.Join(", ", options.Commands.Send),
            _clearWordsText = string.Join(", ", options.Commands.Clear),
            _undoWordsText = string.Join(", ", options.Commands.Undo),
            _backspaceWordsText = string.Join(", ", options.Commands.Backspace),
            _cancelSessionWordsText = string.Join(", ", options.Commands.CancelSession),
            _wakeWordsText = string.Join(", ", options.Wake.Words),
            _wakeThreshold = options.Wake.Threshold,
            _sleepAfterSeconds = options.Wake.SleepAfterSeconds,
            _inputDevice = options.Audio.InputDevice,
            _vadThreshold = options.Audio.VadThreshold,
            _silenceSeconds = options.Audio.SilenceSeconds,
            _maxSegmentSeconds = options.Audio.MaxSegmentSeconds,
            _polishEnabled = options.Polish.Enabled,
            _polishMode = options.Polish.Mode,
            _polishMinConfidence = options.Polish.MinConfidence,
            _polishEngine = options.Polish.Engine,
            _onlineBaseUrl = options.Polish.OnlineBaseUrl ?? "",
            _onlineApiKey = options.Polish.OnlineApiKey ?? "",
            _onlineModel = string.IsNullOrWhiteSpace(options.Polish.OnlineModel) ? "gpt-4o-mini" : options.Polish.OnlineModel,
            _onlineTimeoutSeconds = options.Polish.OnlineTimeoutSeconds,
            _simplified = options.Output.Simplified,
            _paste = options.Output.Paste,
            _outputAutoEnter = options.Output.AutoEnter,
            _targetWindowTitle = options.Output.TargetWindowTitle,
            _targetInputName = options.Output.TargetInputName,
            _ttsEnabled = options.TtsEnabled,
            _speechEnabled = options.Speech.Enabled,
            _speechBackend = options.Speech.Backend,
            _speechApiKey = options.Speech.ApiKey ?? "",
            _speechRate = options.Speech.Rate,
            _staticFile = options.Hotwords.StaticFile,
            _screenEnabled = options.Hotwords.ScreenEnabled,
            _biasMaxTerms = options.Hotwords.BiasMaxTerms,
            _idleSeconds = options.Reminder.IdleSeconds,
            _overlayEnabled = options.Ui.OverlayEnabled,
            _overlaySizePx = options.Ui.OverlaySizePx,
            _panelEnabled = options.Ui.PanelEnabled,
            _panelMaxHeight = options.Ui.PanelMaxHeight,
            _panelFontPx = options.Ui.PanelFontPx?.ToString() ?? "",
            _reduceMotion = string.IsNullOrWhiteSpace(options.Ui.ReduceMotion) ? "System" : options.Ui.ReduceMotion,
            _asrBackend = options.Asr.Backend,
            _asrEngine = options.Asr.Engine,
            _asrDeviceId = options.Asr.DeviceId ?? "",
            _asrCpuThreads = options.Asr.CpuThreads,
            _asrWarmupOnStart = options.Asr.WarmupOnStart,
            _asrAllowLocalFallback = options.Asr.AllowLocalFallback,
            _asrStreamingPreview = options.Asr.StreamingPreview,
            _asrStreamingTranscribe = options.Asr.StreamingTranscribe,
            _assistantEnabled = options.Assistant.Enabled,
            _workModeIndex = options.Assistant.Enabled ? 1 : 0,
            _toAssistantWordsText = string.Join(", ", options.Commands.ToAssistant),
            _assistantHangUpTimeoutMs = options.Assistant.HangUpTimeoutMs, _assistantIdleHangUpSeconds = options.Assistant.IdleHangUpSeconds,
            _assistantAllowDictationFallback = options.Assistant.AllowDictationFallback,
        };
    }

    public AppOptions ToOptions(AppOptions baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        var words = _wakeWordsText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        int? font = int.TryParse(_panelFontPx, out var parsed) && parsed > 0 ? parsed : null;
        return baseline with
        {
            Autostart = _autostart,
            TtsEnabled = _ttsEnabled,
            InputMode = _inputModeIndex == 1 ? InputMode.VoiceWake : InputMode.PushToTalk,
            Ptt = baseline.Ptt with
            {
                Keys = HotkeyText.Parse(_pttKeysText),
                PrerollMs = ClampInt(_prerollMs, 0, 800),
                ReleaseGraceMs = ClampInt(_releaseGraceMs, 0, 500),
                MinSeconds = Math.Clamp(_minSeconds, 0.1, 2),
                AutoEnter = _pttAutoEnter,
                KeepModel = _keepModel,
                KeepStream = _keepStream,
                SuppressWindowsKey = _suppressWindowsKey,
            },
            Commands = baseline.Commands with
            {
                Send = ParseWords(_sendWordsText, baseline.Commands.Send),
                Clear = ParseWords(_clearWordsText, baseline.Commands.Clear),
                Undo = ParseWords(_undoWordsText, baseline.Commands.Undo),
                Backspace = ParseWords(_backspaceWordsText, baseline.Commands.Backspace),
                CancelSession = ParseWords(_cancelSessionWordsText, baseline.Commands.CancelSession),
                ToAssistant = ParseWords(_toAssistantWordsText, baseline.Commands.ToAssistant),
            },
            Wake = baseline.Wake with
            {
                Words = words.Length == 0 ? baseline.Wake.Words : words,
                Threshold = Math.Clamp(_wakeThreshold, 0.05, 0.5),
                SleepAfterSeconds = ClampInt(_sleepAfterSeconds, 30, 3600),
            },
            Audio = baseline.Audio with
            {
                InputDevice = _inputDevice ?? "",
                VadThreshold = Math.Clamp(_vadThreshold, 0.1, 0.9),
                SilenceSeconds = Math.Clamp(_silenceSeconds, 0.2, 2),
                MaxSegmentSeconds = Math.Clamp(_maxSegmentSeconds, 3, 30),
            },
            Polish = baseline.Polish with
            {
                Enabled = _polishEnabled,
                Mode = string.IsNullOrWhiteSpace(_polishMode) ? baseline.Polish.Mode : _polishMode,
                MinConfidence = Math.Clamp(_polishMinConfidence, 0.3, 0.9),
                Engine = _polishEngine,
                OnlineBaseUrl = _onlineBaseUrl.Trim(),
                OnlineApiKey = _onlineApiKey.Trim(),
                OnlineModel = string.IsNullOrWhiteSpace(_onlineModel) ? "gpt-4o-mini" : _onlineModel.Trim(),
                OnlineTimeoutSeconds = ClampInt(_onlineTimeoutSeconds, OnlineEndpoint.MinTimeoutSeconds, OnlineEndpoint.MaxTimeoutSeconds),
            },
            Output = baseline.Output with
            {
                Simplified = _simplified,
                TargetWindowTitle = _targetWindowTitle ?? "",
                TargetInputName = _targetInputName ?? "",
            },
            Speech = baseline.Speech with
            {
                Enabled = _speechEnabled,
                Backend = string.IsNullOrWhiteSpace(_speechBackend) ? baseline.Speech.Backend : _speechBackend,
                Rate = Math.Clamp(_speechRate, 0.5, 2),
                ApiKey = string.IsNullOrWhiteSpace(_speechApiKey) ? null : _speechApiKey.Trim(),
            },
            Hotwords = baseline.Hotwords with
            {
                StaticFile = string.IsNullOrWhiteSpace(_staticFile) ? baseline.Hotwords.StaticFile : _staticFile,
                ScreenEnabled = _screenEnabled,
                BiasMaxTerms = ClampInt(_biasMaxTerms, 20, 500),
            },
            Reminder = baseline.Reminder with { IdleSeconds = ClampInt(_idleSeconds, 5, 600) },
            Ui = baseline.Ui with
            {
                OverlayEnabled = _overlayEnabled,
                OverlaySizePx = ClampInt(_overlaySizePx, 32, 96),
                PanelEnabled = _panelEnabled,
                PanelMaxHeight = ClampInt(_panelMaxHeight, 120, 480),
                PanelFontPx = font,
                ReduceMotion = _reduceMotion is "Reduce" or "Off" ? _reduceMotion : "System",
            },
            Asr = ApplyAsrDraft(baseline.Asr),
            Assistant = baseline.Assistant with { Enabled = _assistantEnabled, HangUpTimeoutMs = ClampHangUpTimeoutMs(_assistantHangUpTimeoutMs), IdleHangUpSeconds = ClampIdleHangUpSeconds(_assistantIdleHangUpSeconds), AllowDictationFallback = _assistantAllowDictationFallback },
        };
    }

    private static string[] ParseWords(string text, IReadOnlyList<string> fallback)
    {
        var words = text.Split(new[] { ',', '，' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? fallback.ToArray() : words;
    }
    private static int ClampInt(double value, int min, int max) =>
        (int)Math.Clamp(Math.Round(value), min, max);
}
