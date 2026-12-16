using Avalonia.Threading;
using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.ViewModels;

public sealed partial class SettingsViewModel : Bindable
{
    private readonly IAppSettings _settings;
    private readonly IAudioSource _audio;
    private readonly AsrOptions _startupAsr;
    private readonly IAudioCapture? _capture;
    private readonly PolishOptions _startupPolish;
    private readonly IGlobalHotkey _hotkey;
    private readonly IAutostart _autostart;
    private readonly IComputeDeviceProbe _computeDevices;
    private readonly IInferenceHost? _host;
    private readonly IStaticTermStore _staticTerms;
    private readonly IOnlineModelCatalog? _models;

    /// <summary>试听用。为 null 时界面不显示试听按钮（例如纯配置测试场景）。</summary>
    private readonly ISpeechService? _speech;

    /// <summary>保存成功后触发。界面收到后弹 2 秒轻提示（见 <c>SaveToast</c>）。</summary>
    public event EventHandler? SaveSucceeded;

    private string _staticTermsMessage = "";
    private bool _staticTermsFailed;
    private bool _staticTermsLoading = true;
    private bool _saveFailed;
    private string _saveErrorMessage = "";
    private bool _devicesFailed;
    private string _autostartMessage = "";
    private bool _listeningForHotkey;
    private string? _captureHint;

    // 保存时是否仍需要进程内宿主：启动快照与新配置比较，决定释放显存还是提示重启。
    private bool _startupNeedsHost;
    private string _inferenceReleaseMessage = "";
    private bool _inferenceRestartHint;

    public SettingsViewModel(IAppSettings settings, IAudioSource audio, IGlobalHotkey hotkey, IAutostart autostart, IComputeDeviceProbe computeDevices, AsrOptions startupAsr, IInferenceHost? host, IStaticTermStore staticTerms, ProviderSettingsViewModel? providers = null, IOnlineModelCatalog? models = null, IAudioCapture? capture = null, ISpeechService? speech = null, EditionProfile? edition = null, bool hasLocalRuntime = true)
    {
        _settings = settings;
        _audio = audio;
        _capture = capture;
        _speech = speech;
        _hotkey = hotkey;
        _autostart = autostart;
        _computeDevices = computeDevices;
        _models = models;
        Draft = SettingsDraft.From(settings.Current);
        Devices = LoadDevices();
        _staticTerms = staticTerms;
        _host = host;
        _startupAsr = startupAsr;
        InitEdition(edition, hasLocalRuntime);
        _startupPolish = settings.Current.Polish;
        ProviderSettings = providers;
        providers?.Refresh();
        // 在下拉里选中某个供应商后，把引擎下拉同步成「语音供应商」：
        // 否则会出现「已选用 mosslive」与「引擎：进程内」同时成立的矛盾界面。
        if (providers is not null)
        {
            providers.SelectionRequested += (_, _) =>
            {
                ApplyProviderSelectionToDraft();
                // 供应商换了，声明也换了：实时能力说明与预览开关跟着变。
                NotifyRealtimeCapability();
            };
        }
        if (host is not null)
        {
            // 必须走 UiDispatch：本类在 Avalonia 初始化之前就被构造，
            // 它的构造函数会启动后台任务，回调早于调度器就绪时直接访问 Dispatcher.UIThread
            // 会把调度器绑到后台线程，随后主线程初始化即崩溃。详见 UiDispatch。
            host.BackendChanged += (_, _) => UiDispatch.Post(() => OnPropertyChanged(nameof(ActiveInferenceText)));
        }

        Draft.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsDraft.AsrBackend)) OnPropertyChanged(nameof(GpuDevices));
            if (e.PropertyName is nameof(SettingsDraft.AsrEngine) or nameof(SettingsDraft.AsrStreamingPreview))
            {
                NotifyRealtimeCapability();
            }
            if (e.PropertyName is nameof(SettingsDraft.AsrEngine) or nameof(SettingsDraft.AsrAllowLocalFallback) or nameof(SettingsDraft.PolishEngine))
            {
                OnPropertyChanged(nameof(ShowsLocalModelLoadHint));
                OnPropertyChanged(nameof(ShowProviderPanel));
            }
            if (e.PropertyName is nameof(SettingsDraft.WorkModeIndex) or nameof(SettingsDraft.AssistantEnabled))
            {
                OnPropertyChanged(nameof(AssistantUnavailable));
                OnPropertyChanged(nameof(AssistantUnavailableText));
                OnPropertyChanged(nameof(ShowProviderPanel));
            }
        };
        _settings.Changed += (_, _) => UiDispatch.Post(() => OnPropertyChanged(nameof(ActiveInferenceText)));
        _ = RefreshInventoryAsync();
        PolishModes = ["Light", "Deep", "Mail", "GenZ", "Tech", "Spec", "Review"];
        SpeechBackends = ["Auto", "CrossPlatform", "Edge", "WindowsSapi"];

        AsrEngines = Enum.GetValues<AsrEngineKind>();
        PolishEngines = Enum.GetValues<PolishEngineKind>();
        SaveCommand = new AsyncRelayCommand(SaveAsync);
        OpenPermissionCommand = new RelayCommand(hotkey.OpenPermissionSettings);
        RescanDevicesCommand = new RelayCommand(RescanDevices);
        PreviewCommand = new RelayCommand(() => _ = PreviewAsync(), () => CanPreview);
        InitializeOnlineModels();
        _ = LoadStaticTermsAsync();
        _startupNeedsHost = InferenceTopology.NeedsInProcessHost(settings.Current.Asr, settings.Current.Polish);
    }

    /// <summary>设置页上的可编辑草稿。</summary>
    public SettingsDraft Draft { get; }

    /// <summary>供应商参数区（05 §5）。为 null 表示未注册，界面隐藏该区。</summary>
    public ProviderSettingsViewModel? ProviderSettings { get; }

    /// <summary>是否注入了供应商参数区。</summary>
    public bool HasProviders => ProviderSettings is not null;


    /// <summary>是否显示试听按钮。未注入播报服务时不显示，避免点了没反应。</summary>
    public bool HasSpeech => _speech is not null;

    /// <summary>当前草稿是否会加载本地模型：用于系统页的显存占用提示。</summary>
    public bool ShowsLocalModelLoadHint =>
        InferenceTopology.NeedsInProcessHost(
            new AsrOptions { Engine = Draft.AsrEngine, AllowLocalFallback = Draft.AsrAllowLocalFallback },
            new PolishOptions { Engine = Draft.PolishEngine });

    public UiOptions Ui => _settings.Current.Ui;

    public AppOptions Current => _settings.Current;

    /// <summary>选了语音助理但没选实时供应商：提示用户去哪补，否则唤醒会白叫。</summary>
    public bool AssistantUnavailable =>
        Draft.IsAssistantMode && string.IsNullOrEmpty(Current.Provider?.ActiveFor(ProviderSlot.Realtime));

    public string AssistantUnavailableText => AssistantUnavailable ? ShellPages.AssistantUnavailable : string.Empty;

    public Task SaveOptionsAsync(AppOptions options, CancellationToken cancellationToken) => _settings.SaveAsync(options, cancellationToken);



    public IReadOnlyList<AudioDevice> Devices { get; private set; }

    public IReadOnlyList<string> PolishModes { get; }

    public IReadOnlyList<string> SpeechBackends { get; }

    public IReadOnlyList<InferenceBackendChoice> AsrBackendChoices { get; } =
    [
        new(ComputeBackend.Auto, SettingLabels.Choice(ComputeBackend.Auto)),
        new(ComputeBackend.Cpu, SettingLabels.Choice(ComputeBackend.Cpu)),
        new(ComputeBackend.Vulkan, SettingLabels.Choice(ComputeBackend.Vulkan)),
        new(ComputeBackend.Cuda, SettingLabels.Choice(ComputeBackend.Cuda)),
    ];

    public string CpuCapacityText => SettingLabels.CpuCapacity(Environment.ProcessorCount);

    public string ActiveInferenceText => _settings.Current.Asr.Engine == AsrEngineKind.Provider
        ? ProviderActiveText()
        : _host is null ? SettingLabels.ActiveInferenceExternal
        : _host.ActiveBackend is { } backend
            ? SettingLabels.ActiveInferenceEffective(SettingLabels.Choice(backend), _host.ActiveDetail)
            : SettingLabels.ActiveInferenceNotReady;

    /// <summary>
    /// 实时出字能力的只读说明。判定依据是引擎与供应商声明，不给用户选：
    /// 进程内引擎是整段识别，声明不了流式；供应商能不能出中间结果由 manifest 决定。
    /// </summary>
    public string RealtimeCapabilityText => DescribeRealtimeCapability();

    /// <summary>实时预览开关只在「供应商引擎 + 供应商声明 streaming」时才有意义，其余情况隐藏。</summary>
    public bool ShowStreamingPreviewSwitch =>
        Draft.IsProviderInference && SelectedProviderCapabilities() is { Streaming: true };

    /// <summary>
    /// 「实时预览草稿」是否可用。声明了 streaming 但 partial=none 时可以按住即识别，
    /// 只是没有中途草稿可上屏；两者用同一个显隐会把这种供应商的开关藏掉。
    /// </summary>
    public bool ShowStreamingPreviewDraftSwitch =>
        Draft.IsProviderInference && SelectedProviderCapabilities() is { Streaming: true, Partial: not PartialMode.None };

    private ProviderCapabilities? SelectedProviderCapabilities() =>
        ProviderSettings?.Selected?.Registered.Descriptor.Capabilities;

    private string DescribeRealtimeCapability()
    {
        // 用草稿而不是已存配置：用户刚把引擎改成供应商还没保存时，说明就该跟着变。
        if (!Draft.IsProviderInference)
        {
            return SettingLabels.RealtimeUnsupportedInProcess;
        }

        return SelectedProviderCapabilities() switch
        {
            null => SettingLabels.RealtimeUnsupportedProvider,
            { Streaming: false } => SettingLabels.RealtimeUnsupportedProvider,
            _ => SettingLabels.RealtimeSupported,
        };
    }

    /// <summary>实时能力相关属性一起通知：说明文字与开关显隐绑定同一组事实。</summary>
    private void NotifyRealtimeCapability()
    {
        OnPropertyChanged(nameof(RealtimeCapabilityText));
        OnPropertyChanged(nameof(ShowStreamingPreviewSwitch));
        OnPropertyChanged(nameof(ShowStreamingPreviewDraftSwitch));
    }

    /// <summary>
    /// 选了供应商引擎时的生效说明。是否回落进程内由「允许回退」开关决定，
    /// 必须写出来，否则界面只有一句“当前模型尚未就绪”会让人以为整体挂了。
    /// </summary>
    private string ProviderActiveText()
    {
        var active = _settings.Current.Provider.ActiveFor(ProviderSlot.Asr);
        var fallback = _settings.Current.Asr.AllowLocalFallback;
        return active.Length == 0
            ? fallback ? SettingLabels.ActiveInferenceProviderPending : SettingLabels.ActiveInferenceProviderPendingNoFallback
            : fallback ? SettingLabels.ActiveInferenceProvider(active) : SettingLabels.ActiveInferenceProviderNoFallback(active);
    }

    /// <summary>
    /// 保存前的线上整理校验。返回 null 表示可保存，否则是给用户看的拒绝原因。
    /// 只在选了线上时才校验；选本地时旧字段带着不影响整理。
    /// </summary>
    public static string? ValidateOnline(PolishOptions polish)
    {
        ArgumentNullException.ThrowIfNull(polish);
        if (polish.Engine != PolishEngineKind.Online)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(polish.OnlineBaseUrl))
        {
            return SettingLabels.OnlineBaseUrlRequired;
        }

        if (!OnlineEndpoint.TryCreate(polish.OnlineBaseUrl, out _))
        {
            return SettingLabels.OnlineBaseUrlInvalid;
        }

        if (string.IsNullOrWhiteSpace(polish.OnlineApiKey))
        {
            return SettingLabels.OnlineApiKeyRequired;
        }

        return null;
    }

    /// <summary>保存失败的具体原因。空串表示没有可展示的原因，用默认失败文案。</summary>
    public string SaveErrorMessage
    {
        get => _saveErrorMessage;
        private set
        {
            if (SetField(ref _saveErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasSaveError));
                OnPropertyChanged(nameof(SaveFailedText));
            }
        }
    }

    public bool HasSaveError => _saveErrorMessage.Length > 0;

    /// <summary>保存失败时显示的文字。有具体原因就显示原因，否则用通用失败文案。</summary>
    public string SaveFailedText => HasSaveError ? _saveErrorMessage : SettingLabels.SaveFailedGeneric;

    public IReadOnlyList<AsrEngineKind> AsrEngines { get; }

    public IReadOnlyList<PolishEngineKind> PolishEngines { get; }

    public AsyncRelayCommand SaveCommand { get; }
    public RelayCommand OpenPermissionCommand { get; }
    public RelayCommand RescanDevicesCommand { get; }

    public string HotkeyStatus => _captureHint ?? _hotkey.StatusText;

    public void ArmHotkeyCapture()
    {
        _listeningForHotkey = true;
        _captureHint = "\u8bf7\u6309\u4e0b\u7ec4\u5408\u952e\uff0c\u677e\u5f00\u540e\u7acb\u5373\u751f\u6548";
        NotifyHotkey();
        _hotkey.ArmChordCapture();
    }


    public bool CanOpenPermissionSettings => _hotkey.CanOpenPermissionSettings;
    public string AutostartMessage
    {
        get => _autostartMessage;
        private set
        {
            if (_autostartMessage == value)
            {
                return;
            }

            SetField(ref _autostartMessage, value);
            OnPropertyChanged(nameof(HasAutostartMessage));
        }
    }

    public bool HasAutostartMessage => _autostartMessage.Length > 0;

    public void ShowAutostartFailure(string? reason)
    {
        AutostartMessage = string.IsNullOrWhiteSpace(reason) ? ShellPages.AutostartWriteFailed : reason;
    }


    public bool SaveFailed
    {
        get => _saveFailed;
        private set => SetField(ref _saveFailed, value);
    }

    /// <summary>设备枚举抛异常（成功但为空是另一回事，见 <see cref="NoInputDevice"/>）。</summary>
    public bool DevicesFailed => _devicesFailed;

    private void NotifyHotkey()
    {
        OnPropertyChanged(nameof(HotkeyStatus));
        OnPropertyChanged(nameof(CanOpenPermissionSettings));
    }
    private void OnChordCaptured(object? sender, Netor.Sayinput.Domain.Models.HotkeyChordCapturedEventArgs e)
    {
        if (!_listeningForHotkey)
        {
            return;
        }

        _listeningForHotkey = false;
        var keys = e.Keys.ToArray();
        UiDispatch.Post(() => ApplyCapturedChord(keys));
    }

    private async void ApplyCapturedChord(IReadOnlyList<string> keys)
    {
        Draft.PttKeysText = HotkeyText.Format(keys);
        _captureHint = "\u5df2\u6539\u6210\u65b0\u7ec4\u5408\uff0c\u53ef\u76f4\u63a5\u6309\u4f4f\u6d4b\u8bd5";
        NotifyHotkey();
        try
        {
            var current = _settings.Current;
            await _settings.SaveAsync(current with { Ptt = current.Ptt with { Keys = keys } }, CancellationToken.None).ConfigureAwait(true);
            SaveFailed = false;
            SaveSucceeded?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception)
        {
            SaveFailed = true;
        }
    }

    /// <summary>
    /// 配置已经落盘，采集泵会按退避重试并在恢复后自动接上。
    /// </summary>
    private async Task ApplyInputDeviceAsync(string previousDevice, string wanted)
    {
        if (_capture is null)
        {
            return;
        }

        if (string.Equals(previousDevice, wanted, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            await _capture.SwitchDeviceAsync(
                string.IsNullOrWhiteSpace(wanted) ? null : wanted,
                CancellationToken.None).ConfigureAwait(true);
            _deviceSwitchFailed = false;
        }
        catch (Exception)
        {
            // 切不过去不能让保存失败：配置已经落盘，采集泵会按退避重试并在恢复后自动接上。
            _deviceSwitchFailed = true;
        }

        DropDevices(LoadDevices());
        OnPropertyChanged(nameof(DeviceSwitchFailed));
    }
}