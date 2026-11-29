using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>下拉和热键的显示名。设备枚举拿到的是端点 ID，这里只负责给人看的文字。</summary>
public static class SettingLabels
{
    public const string DefaultDevice = "默认设备";
    public static readonly Func<object?, string?> DeviceText = static item =>
        item is AudioDevice device ? DeviceName(device) : "";

    public static readonly Func<object?, object?> DeviceValue = static item =>
        item is AudioDevice device ? device.Id : "";

    public static readonly string[] Motion = ["System", "Reduce", "Off"];

    public static IReadOnlyList<AudioDevice> WithDefault(IReadOnlyList<AudioDevice> found)
    {
        var list = new List<AudioDevice> { new("", DefaultDevice, found.All(static device => !device.IsDefault)) };
        list.AddRange(found);
        return list;
    }

    public static string DeviceName(AudioDevice device)
    {
        var name = string.IsNullOrWhiteSpace(device.Name) ? DefaultDevice : device.Name;
        return device.IsDefault && device.Id.Length > 0 ? name + "（默认）" : name;
    }

    public static string Choice(object? item) => item switch
    {
        ComputeBackend.Auto => "自动 Auto",
        ComputeBackend.Cpu => "CPU",
        ComputeBackend.Vulkan => "Vulkan",
        ComputeBackend.Cuda => "CUDA",
        AsrEngineKind.InProcess => "进程内 InProcess",
        AsrEngineKind.Http => "HTTP 降级",
        "Auto" => "自动 Auto",
        "CrossPlatform" => "跨平台",
        "WindowsSapi" => "Windows SAPI",
        "System" => "跟随系统 System",
        "Reduce" => "减少 Reduce",
        "Off" => "关闭 Off",
        _ => item?.ToString() ?? "",
    };

    public static readonly Func<object?, string?> ChoiceText = Choice;


    public static string Hotkey(string key) => key.Trim().ToLowerInvariant() switch
    {
        "left windows" or "right windows" or "lwin" or "win" => "Win",
        "left alt" or "right alt" or "alt" => "Alt",
        "left ctrl" or "right ctrl" or "ctrl" => "Ctrl",
        "left shift" or "right shift" or "shift" => "Shift",
        "" => "",
        _ => char.ToUpperInvariant(key.Trim()[0]) + key.Trim()[1..].ToLowerInvariant(),
    };
}
