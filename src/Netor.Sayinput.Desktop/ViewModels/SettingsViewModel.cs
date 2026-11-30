using Avalonia.Threading;
using Netor.Sayinput.Desktop.Mvvm;
using Netor.Sayinput.Desktop.Shell;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.ViewModels;

public sealed class SettingsViewModel : Bindable
{
    private readonly IAppSettings _settings;
    private readonly IAudioSource _audio;
    private readonly IGlobalHotkey _hotkey;
    private readonly IAutostart _autostart;
    private readonly IComputeDeviceProbe _computeDevices;
    private readonly AsrOptions _startupAsr;
    private readonly IInferenceHost? _host;
    private readonly IStaticTermStore _staticTerms;
    private string _staticTermsMessage = "";
    private bool _staticTermsFailed;
    private bool _staticTermsLoading = true;
    private IReadOnlyList<GpuDeviceInfo>? _inventory;
    private bool _saved;
    private bool _saveFailed;
    private bool _devicesFailed;
    private string _autostartMessage = "";
    private bool _listeningForHotkey;
    private string? _captureHint;


    public SettingsViewModel(IAppSettings settings, IAudioSource audio, IGlobalHotkey hotkey, IAutostart autostart, IComputeDeviceProbe computeDevices, AsrOptions startupAsr, IInferenceHost? host, IStaticTermStore staticTerms)
    {
        _settings = settings;
        _audio = audio;
        _hotkey = hotkey;
        _autostart = autostart;
        _computeDevices = computeDevices;
        Draft = SettingsDraft.From(settings.Current);
        Devices = LoadDevices();
        _host = host;
        _staticTerms = staticTerms;
        _startupAsr = startupAsr;
        if (host is not null)
        {
            host.BackendChanged += (_, _) => Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(ActiveInferenceText)));
        }
        Draft.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsDraft.AsrBackend)) OnPropertyChanged(nameof(GpuDevices));
        };
        _settings.Changed += (_, _) => Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(InferenceSaveMessage)));
        _ = RefreshInventoryAsync();
        PolishModes = ["Light", "Deep", "Mail", "GenZ", "Tech", "Spec", "Review"];
        SpeechBackends = ["Auto", "CrossPlatform", "Edge", "WindowsSapi"];

        AsrEngines = Enum.GetValues<AsrEngineKind>();
        SaveCommand = new AsyncRelayCommand(SaveAsync);
        OpenPermissionCommand = new RelayCommand(hotkey.OpenPermissionSettings);
        hotkey.AvailabilityChanged += (_, _) => Dispatcher.UIThread.Post(NotifyHotkey);
        hotkey.ChordCaptured += OnChordCaptured;

        _ = LoadStaticTermsAsync();
    }

    public SettingsDraft Draft { get; }

    public UiOptions Ui => _settings.Current.Ui;

    public AppOptions Current => _settings.Current;

    public Task SaveOptionsAsync(AppOptions options, CancellationToken cancellationToken) => _settings.SaveAsync(options, cancellationToken);



    public IReadOnlyList<AudioDevice> Devices { get; }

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
        [new("", "后端默认设备", 0, Draft.AsrBackend), .. (_inventory ?? []).Where(d => d.Backend == Draft.AsrBackend)];

    public string GpuInventoryText => _inventory is null ? "正在读取显卡型号和显存…"
        : _inventory.Count == 0 ? "未探测到可用的推理显卡。"
        : string.Join(Environment.NewLine, _inventory.Select(static d => d.DisplayName));

    public string CpuCapacityText => $"可用逻辑处理器 {Environment.ProcessorCount} 个。0 表示自动；当前引擎只能限制线程数，不能绑定物理核心。";

    public string ActiveInferenceText => _host is null ? "当前引擎：外部 HTTP 服务"
        : _host.ActiveBackend is { } backend
            ? "当前实际生效：" + SettingLabels.Choice(backend) + (string.IsNullOrWhiteSpace(_host.ActiveDetail) ? "" : "。" + _host.ActiveDetail)
            : "当前模型尚未就绪";

    public string InferenceSaveMessage
    {
        get
        {
            var saved = _settings.Current.Asr;
            var changed = saved.Engine != _startupAsr.Engine || saved.Backend != _startupAsr.Backend
                || saved.CpuThreads != _startupAsr.CpuThreads || (saved.DeviceId ?? "") != (_startupAsr.DeviceId ?? "");
            return changed ? "已保存。重启应用后使用新的推理设置。" : "已保存。推理设置无需重启。";
        }
    }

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

    public AsyncRelayCommand SaveCommand { get; }
    public RelayCommand OpenPermissionCommand { get; }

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


    public bool Saved
    {
        get => _saved;
        private set => SetField(ref _saved, value);
    }

    public bool SaveFailed
    {
        get => _saveFailed;
        private set => SetField(ref _saveFailed, value);
    }

    public bool DevicesFailed
    {
        get => _devicesFailed;
        private set => SetField(ref _devicesFailed, value);
    }

    public string InferenceRestartMessage => SettingLabels.InferenceRestartMessage;

    /// <summary>热词编辑区的状态行：加载中、已载入多少个词、保存结果或失败原因。</summary>
    public string StaticTermsMessage
    {
        get => _staticTermsMessage;
        private set => SetField(ref _staticTermsMessage, value);
    }

    /// <summary>热词编辑区是否处于错误状态（用危险色显示）。</summary>
    public bool StaticTermsFailed
    {
        get => _staticTermsFailed;
        private set => SetField(ref _staticTermsFailed, value);
    }

    /// <summary>热词是否还在加载；加载中禁用编辑框，避免用户刚输入就被覆盖。</summary>
    public bool StaticTermsLoading
    {
        get => _staticTermsLoading;
        private set
        {
            if (SetField(ref _staticTermsLoading, value))
            {
                OnPropertyChanged(nameof(StaticTermsEditable));
            }
        }
    }

    public bool StaticTermsEditable => !_staticTermsLoading;

    /// <summary>重新从文件读取热词，丢弃编辑框里的未保存改动。供「重新载入」使用。</summary>
    public Task ReloadStaticTermsAsync() => LoadStaticTermsAsync();

    private async Task LoadStaticTermsAsync()
    {
        StaticTermsLoading = true;
        StaticTermsFailed = false;
        try
        {
            var document = await _staticTerms.ReadAsync(CancellationToken.None).ConfigureAwait(true);
            Draft.MarkStaticTermsSaved(document.EditorText);
            StaticTermsMessage = document.Exists
                ? $"已从 {document.Path} 载入 {document.TermCount} 个词。保存后会立即生效。"
                : $"还没找到术语表文件，保存时会新建：{document.Path}";
        }
        catch (Exception ex)
        {
            Draft.MarkStaticTermsSaved(string.Empty);
            StaticTermsMessage = "读取热词文件失败：" + ex.Message;
            StaticTermsFailed = true;
        }
        finally
        {
            StaticTermsLoading = false;
        }
    }


    private IReadOnlyList<AudioDevice> LoadDevices()
    {
        try
        {
            return SettingLabels.WithDefault(_audio.EnumerateDevices());
        }
        catch (Exception)
        {
            DevicesFailed = true;
            return SettingLabels.WithDefault([]);
        }
    }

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
            Saved = true;
            SaveFailed = false;
        }
        catch (Exception)
        {
            SaveFailed = true;
        }
    }



    private async Task SaveAsync()
    {
        Saved = false;
        SaveFailed = false;
        try
        {
            var previous = _settings.Current.Autostart;
            var next = Draft.ToOptions(_settings.Current);
            await _settings.SaveAsync(next, CancellationToken.None).ConfigureAwait(true);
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

            Saved = true;
        }
        catch (Exception)
        {
            SaveFailed = true;
        }
    }

    /// <summary>
    /// 把编辑框里的热词写回 terms.txt。没改过就跳过，避免无谓地重写文件。
    /// 返回 false 表示写入失败，调用方不应报「已保存」。
    /// </summary>
    private async Task<bool> SaveStaticTermsAsync()
    {
        if (!Draft.IsStaticTermsDirty)
        {
            return true;
        }

        try
        {
            var result = await _staticTerms.SaveAsync(Draft.StaticTermsText, CancellationToken.None).ConfigureAwait(true);
            if (!result.Succeeded)
            {
                StaticTermsMessage = result.Error ?? "热词写入失败。";
                StaticTermsFailed = true;
                return false;
            }

            Draft.MarkStaticTermsSaved(Draft.StaticTermsText);
            StaticTermsMessage = result.Warning
                ?? $"已保存 {result.TermCount} 个热词到 {result.Path}。";
            StaticTermsFailed = result.Warning is not null;
            return true;
        }
        catch (Exception ex)
        {
            StaticTermsMessage = "热词写入失败：" + ex.Message;
            StaticTermsFailed = true;
            return false;
        }
    }
}
