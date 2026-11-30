using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>
/// 按当前系统选择采集源。不支持的系统在启动时失败，而不是假装在录音。
/// 采集线程异常退出必须留下日志：否则界面停在「正在说话…」却查不到原因（03 §8、FR-AUDIO-09）。
/// </summary>
public static class PlatformAudioSource
{
    public static IAudioSource Create(ILoggerFactory? loggers = null)
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsWasapiAudioSource(loggers?.CreateLogger<WindowsWasapiAudioSource>());
        }
        if (OperatingSystem.IsMacOS())
        {
            return new CoreAudioQueueSource();
        }

        if (OperatingSystem.IsLinux())
        {
            return new AlsaAudioSource(loggers?.CreateLogger<AlsaAudioSource>());
        }

        return new UnsupportedAudioSource();
    }
}

internal sealed class UnsupportedAudioSource : IAudioSource
{
    public bool IsRunning => false;

    public string? ActiveDeviceId => null;

    public IReadOnlyList<AudioDevice> EnumerateDevices() => [];

    public Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct) =>
        throw new PlatformNotSupportedException("当前系统没有可用的采集实现。");

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
