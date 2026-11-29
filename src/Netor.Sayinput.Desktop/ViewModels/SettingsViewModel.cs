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
    private bool _saved;
    private bool _saveFailed;
    private bool _devicesFailed;
    private string _autostartMessage = "";
    private bool _listeningForHotkey;
    private string? _captureHint;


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
        hotkey.ChordCaptured += OnChordCaptured;

    }

    public SettingsDraft Draft { get; }

    public UiOptions Ui => _settings.Current.Ui;

    public IReadOnlyList<AudioDevice> Devices { get; }

    public IReadOnlyList<string> PolishModes { get; }

    public IReadOnlyList<string> SpeechBackends { get; }

    public IReadOnlyList<ComputeBackend> AsrBackends { get; }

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
            Saved = true;
        }
        catch (Exception)
        {
            SaveFailed = true;
        }
    }
}
