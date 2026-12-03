using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.ViewModels;

/// <summary>
/// 输入设备下拉的数据来源（FR-AUDIO-07）。单独成文件是因为主 ViewModel 已接近 400 行上限，
/// 而设备枚举失败、没有设备、没有默认设备这三种情形要分别提示，代码不宜塞在一处。
/// </summary>
public sealed partial class SettingsViewModel
{
    private bool _noInputDevice;
    private bool _noDefaultInputDevice;
    private bool _deviceSwitchFailed;

    /// <summary>上一次保存切换输入设备是否失败。配置已经落盘，采集泵会自己重试。</summary>
    public bool DeviceSwitchFailed => _deviceSwitchFailed;

    /// <summary>系统一个录音端点都没有：多半是没插麦克风，或被隐私设置禁用。</summary>
    public bool NoInputDevice => _noInputDevice;

    /// <summary>有设备但系统没给默认端点，只能手动选一个。</summary>
    public bool NoDefaultInputDevice => _noDefaultInputDevice;

    public string InputDeviceHint => _noInputDevice ? SettingLabels.NoInputDevice
        : _noDefaultInputDevice ? SettingLabels.NoDefaultInputDevice
        : "";

    public bool HasInputDeviceHint => InputDeviceHint.Length > 0;

    /// <summary>重新枚举设备。用户插上麦克风后不需要重启软件。</summary>
    public void RescanDevices()
    {
        _deviceSwitchFailed = false;
        DropDevices(LoadDevices());
    }

    private void DropDevices(IReadOnlyList<AudioDevice> devices)
    {
        Devices = devices;
        OnPropertyChanged(nameof(Devices));
        OnPropertyChanged(nameof(DevicesFailed));
        OnPropertyChanged(nameof(InputDeviceHint));
        OnPropertyChanged(nameof(HasInputDeviceHint));
        OnPropertyChanged(nameof(NoInputDevice));
        OnPropertyChanged(nameof(NoDefaultInputDevice));
    }

    private IReadOnlyList<AudioDevice> LoadDevices()
    {
        try
        {
            var found = _audio.EnumerateDevices();
            _devicesFailed = false;
            _noInputDevice = found.Count == 0;
            _noDefaultInputDevice = !_noInputDevice && found.All(static device => !device.IsDefault);
            return SettingLabels.WithDefault(found);
        }
        catch (Exception)
        {
            _devicesFailed = true;
            _noInputDevice = false;
            _noDefaultInputDevice = false;
            return SettingLabels.WithDefault([]);
        }
    }
}
