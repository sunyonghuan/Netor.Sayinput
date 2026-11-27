using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 平台采集源。回调线程只把块交给 <see cref="IAudioCapture"/>，禁止锁等待、I/O 与日志写盘（02 §6.1 T1）。
/// </summary>
public interface IAudioSource : IAsyncDisposable
{
    bool IsRunning { get; }

    string? ActiveDeviceId { get; }

    IReadOnlyList<AudioDevice> EnumerateDevices();

    /// <summary>开始采集。块回调必须非阻塞；取消只停止启动，不在回调内等待。</summary>
    Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct);

    Task StopAsync(CancellationToken ct);
}
