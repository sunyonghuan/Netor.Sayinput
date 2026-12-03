namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 采集故障的用户可见文案。放 Infrastructure 而不是 Desktop：
/// 故障由采集泵判定，只有这里知道是「设备不在」还是「设备打不开」（FR-AUDIO-09）。
/// </summary>
public static class AudioWarnings
{
    public const string DeviceMissing = "没有可用的录音设备。请接上麦克风，或在设置里重新检测。";

    public const string DeviceOpenFailed = "录音设备打不开，可能被其它程序占用。关闭占用程序后会自动重试。";
}
