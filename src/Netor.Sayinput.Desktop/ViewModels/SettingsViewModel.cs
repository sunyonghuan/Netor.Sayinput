using Avalonia.Threading;
using Netor.Sayinput.Desktop.Mvvm;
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
    private bool _saved;
    private bool _saveFailed;
    private bool _devicesFailed;
    private string _autostartMessage = "";

    public SettingsViewModel(IAppSettings settings, IAudioSource audio, IGlobalHotkey hotkey, IAutostart autostart)
    {
        _settings = settings;
        _audio = audio;
        _hotkey = hotkey;
        _autostart = autostart;
        Draft = SettingsDraft.From(settings.Current);
        Devices = LoadDevices();
        PolishModes = ["Light", "Deep", "Mail", "GenZ"];
        SpeechBackends = ["Auto", "CrossPlatform", "WindowsSapi"];
        AsrBackends = Enum.GetValues<ComputeBackend>();
        AsrEngines = Enum.GetValues<AsrEngineKind>();
        SaveCommand = new AsyncRelayCommand(SaveAsync);
        OpenPermissionCommand = new RelayCommand(hotkey.OpenPermissionSettings);
        hotkey.AvailabilityChanged += (_, _) => Dispatcher.UIThread.Post(NotifyHotkey);
    }

    public SettingsDraft Draft { get; }

    public IReadOnlyList<AudioDevice> Devices { get; }

    public IReadOnlyList<string> PolishModes { get; }

    public IReadOnlyList<string> SpeechBackends { get; }

    public IReadOnlyList<ComputeBackend> AsrBackends { get; }

    public IReadOnlyList<AsrEngineKind> AsrEngines { get; }

    public AsyncRelayCommand SaveCommand { get; }
    public RelayCommand OpenPermissionCommand { get; }

    public string HotkeyStatus => _hotkey.StatusText;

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
        AutostartMessage = string.IsNullOrWhiteSpace(reason) ? "开机自启未能写入系统。" : reason;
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

    private IReadOnlyList<AudioDevice> LoadDevices()
    {
        try
        {
            var found = _audio.EnumerateDevices();
            return found.Count == 0 ? [new AudioDevice("", "default", true)] : found;
        }
        catch (Exception)
        {
            DevicesFailed = true;
            return [new AudioDevice("", "default", true)];
        }
    }
    private void NotifyHotkey()
    {
        OnPropertyChanged(nameof(HotkeyStatus));
        OnPropertyChanged(nameof(CanOpenPermissionSettings));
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
                : next.Autostart ? "已写入系统开机自启。" : "已取消系统开机自启。";
            Saved = true;
        }
        catch (Exception)
        {
            SaveFailed = true;
        }
    }
}
