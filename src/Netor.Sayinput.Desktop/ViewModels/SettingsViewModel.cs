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
    private IReadOnlyList<GpuDeviceInfo>? _inventory;
    private bool _saveFailed;
    private string _saveErrorMessage = "";
    private bool _devicesFailed;
    private string _autostartMessage = "";
    private bool _listeningForHotkey;
    private string? _captureHint;

    public SettingsViewModel(IAppSettings settings, IAudioSource audio, IGlobalHotkey hotkey, IAutostart autostart, IComputeDeviceProbe computeDevices, AsrOptions startupAsr, IInferenceHost? host, IStaticTermStore staticTerms, ProviderSettingsViewModel? providers = null, IOnlineModelCatalog? models = null, IAudioCapture? capture = null, ISpeechService? speech = null)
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
        _host = host;
        _staticTerms = staticTerms;
        _startupAsr = startupAsr;
        _startupPolish = settings.Current.Polish;
        ProviderSettings = providers;
        providers?.Refresh();
        if (host is not null)
        {
            host.BackendChanged += (_, _) => Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(ActiveInferenceText)));
        }

        Draft.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsDraft.AsrBackend)) OnPropertyChanged(nameof(GpuDevices));
        };
        _settings.Changed += (_, _) => Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(ActiveInferenceText)));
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
    }

    /// <summary>设置页上的可编辑草稿。</summary>
    public SettingsDraft Draft { get; }

    /// <summary>供应商参数区（05 §5）。为 null 表示未注册，界面隐藏该区。</summary>
    public ProviderSettingsViewModel? ProviderSettings { get; }

    /// <summary>是否显示供应商参数区。</summary>
    public bool HasProviders => ProviderSettings is not null;

    /// <summary>是否显示试听按钮。未注入播报服务时不显示，避免点了没反应。</summary>
    public bool HasSpeech => _speech is not null;

    public UiOptions Ui => _settings.Current.Ui;

    public AppOptions Current => _settings.Current;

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

    public IReadOnlyList<GpuDeviceInfo> GpuDevices =>
        [new("", SettingLabels.BackendDefaultDevice, 0, Draft.AsrBackend), .. (_inventory ?? []).Where(d => d.Backend == Draft.AsrBackend)];

    public string GpuInventoryText => _inventory is null ? SettingLabels.GpuInventoryLoading
        : _inventory.Count == 0 ? SettingLabels.GpuInventoryEmpty
        : string.Join(Environment.NewLine, _inventory.Select(static d => d.DisplayName));

    public string CpuCapacityText => SettingLabels.CpuCapacity(Environment.ProcessorCount);

    public string ActiveInferenceText => _settings.Current.Asr.Engine == AsrEngineKind.Provider
        ? ProviderActiveText()
        : _host is null ? SettingLabels.ActiveInferenceExternal
        : _host.ActiveBackend is { } backend
            ? SettingLabels.ActiveInferenceEffective(SettingLabels.Choice(backend), _host.ActiveDetail)
            : SettingLabels.ActiveInferenceNotReady;

    /// <summary>
    /// 选了供应商引擎时的生效说明。未选用具体供应商时进程内引擎仍会兜底，
    /// 必须写出来，否则界面只有一句“当前模型尚未就绪”会让人以为整体挂了。
    /// </summary>
    private string ProviderActiveText()
    {
        var active = _settings.Current.Provider.ActiveFor(ProviderSlot.Asr);
        return active.Length == 0
            ? SettingLabels.ActiveInferenceProviderPending
            : SettingLabels.ActiveInferenceProvider(active);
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

    private async Task RefreshInventoryAsync()
    {
        var devices = await Task.Run(LoadGpuDevices).ConfigureAwait(false);
        Dispatcher.UIThread.Post(() =>
        {
            _inventory = devices;
            OnPropertyChanged(nameof(GpuDevices));
            OnPropertyChanged(nameof(GpuInventoryText));
        });
    }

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



    private IReadOnlyList<GpuDeviceInfo> LoadGpuDevices()
    {
        try
        {
            return _computeDevices.Enumerate();
        }
        catch
        {
            return [];
        }
    }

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
        Dispatcher.UIThread.Post(() => ApplyCapturedChord(keys));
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



    private async Task SaveAsync()
    {
        SaveFailed = false;
        SaveErrorMessage = "";
        try
        {
            var previous = _settings.Current.Autostart;
            // 保存会就地替换 Current，所以「旧设备」必须在写盘前取，否则比较永远相等。
            var previousDevice = _settings.Current.Audio.InputDevice ?? "";
            var next = Draft.ToOptions(_settings.Current);

            // 线上整理没填齐时不能写盘：否则重启后引擎拿不到地址与 Key，整理、提词、提醒解析一起失效。
            if (ValidateOnline(next.Polish) is { } rejection)
            {
                SaveErrorMessage = rejection;
                SaveFailed = true;
                return;
            }

            await _settings.SaveAsync(next, CancellationToken.None).ConfigureAwait(true);
            await ApplyInputDeviceAsync(previousDevice, next.Audio.InputDevice ?? "").ConfigureAwait(true);
            var applied = _autostart.Apply(next.Autostart);
            if (!applied.Succeeded)
            {
                Draft.Autostart = previous;
                await _settings.SaveAsync(next with { Autostart = previous }, CancellationToken.None).ConfigureAwait(true);
                ShowAutostartFailure(applied.FailureReason);
                SaveFailed = true;
                return;
            }

            AutostartMessage = next.Autostart == previous
                ? ""
                : next.Autostart ? ShellPages.AutostartEnabled : ShellPages.AutostartDisabled;

            // 热词先写文件：文件写失败就不能报保存成功，否则用户以为热词生效了。
            if (!await SaveStaticTermsAsync().ConfigureAwait(true))
            {
                SaveFailed = true;
                return;
            }

            SaveSucceeded?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception)
        {
            SaveFailed = true;
        }
    }

    /// <summary>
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