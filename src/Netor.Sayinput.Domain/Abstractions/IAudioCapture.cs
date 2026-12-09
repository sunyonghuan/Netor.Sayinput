using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>跨平台音频采集契约（04 §2.2）。实现不得泄漏平台类型。</summary>
public interface IAudioCapture : IAsyncDisposable
{
    bool IsRunning { get; }

    Task StartAsync(CancellationToken ct);

    Task StopAsync(CancellationToken ct);

    /// <summary>PTT 门控：true 才把块送入 VAD。</summary>
    bool PttGate { get; set; }

    /// <summary>待唤醒态时旁路送 KWS，false 时关闭旁路。</summary>
    bool KeywordSpottingEnabled { get; set; }

    /// <summary>持续上行：true 时不论 PTT 是否按下，采集到的音频都旁路给流式监听者（助理实时会话使用）。不影响 VAD 入队。</summary>
    bool ContinuousUplinkEnabled { get; set; }

    /// <summary>设备列表，用于设置页。</summary>
    IReadOnlyList<AudioDevice> EnumerateDevices();

    /// <summary>切换设备。deviceId 为空表示系统默认。</summary>
    Task SwitchDeviceAsync(string? deviceId, CancellationToken ct);
}
