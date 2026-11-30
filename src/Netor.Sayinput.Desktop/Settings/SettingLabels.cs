using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Settings;

/// <summary>下拉和热键的显示名。设备枚举拿到的是端点 ID，这里只负责给人看的文字。</summary>
public static class SettingLabels
{
    public const string InferenceRestartMessage = "推理后端、显卡和 CPU 线程设置保存后，重启应用才会生效。";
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
        ComputeBackend.Auto => "自动选择（软件会选择可用的显卡）",
        ComputeBackend.Cpu => "仅使用 CPU（处理器）",
        ComputeBackend.Vulkan => "使用 Vulkan（跨平台显卡加速）",
        ComputeBackend.Cuda => "使用 CUDA（NVIDIA 显卡加速）",
        AsrEngineKind.InProcess => "进程内（推荐，速度快）",
        AsrEngineKind.Http => "HTTP 降级（外部服务）",
        "Auto" => "自动选择",
        "CrossPlatform" => "跨平台",
        "WindowsSapi" => "Windows 系统语音",
        "System" => "跟随系统",
        "Reduce" => "减少动画",
        "Off" => "关闭动画",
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

/// <summary>推理后端下拉项。界面只显示中文说明，保存仍使用枚举值。</summary>
public sealed record InferenceBackendChoice(ComputeBackend Value, string Label);
