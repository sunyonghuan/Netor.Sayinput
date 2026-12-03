using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// 采集源启动语义（FR-AUDIO-07）。回归背景：旧实现 StartAsync 立刻返回成功，
/// 真正的打开动作在采集线程里失败，调用方以为「已经在录音」，
/// 用户看到的只是面板一直停在「正在说话」。
/// </summary>
[TestClass]
public sealed class WindowsWasapiAudioSourceTests
{
    [TestMethod]
    public async Task 设备缺失时启动直接抛设备不可用()
    {
        // 本机没有录音端点时走的就是这条路径：必须同步抛给调用方，而不是静默起线程。
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("仅 Windows 验证 WASAPI。");
            return;
        }

        var devices = WasapiCaptureSession.Enumerate();
        if (devices.Count > 0)
        {
            Assert.Inconclusive("本机有录音设备，无法复现「无设备」分支。");
            return;
        }

        await using var source = new WindowsWasapiAudioSource();

        await Assert.ThrowsExactlyAsync<AudioDeviceUnavailableException>(
            () => source.StartAsync(null, _ => true, CancellationToken.None));
        Assert.IsFalse(source.IsRunning);
    }

    [TestMethod]
    public async Task 指定不存在的设备时启动抛设备不可用()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("仅 Windows 验证 WASAPI。");
            return;
        }

        await using var source = new WindowsWasapiAudioSource();

        await Assert.ThrowsExactlyAsync<AudioDeviceUnavailableException>(
            () => source.StartAsync("{0.0.0.00000000}.{no-such-device}", _ => true, CancellationToken.None));
        Assert.IsFalse(source.IsRunning);
    }

    [TestMethod]
    public async Task 停止未启动的采集不抛异常()
    {
        await using var source = new WindowsWasapiAudioSource();

        await source.StopAsync(CancellationToken.None);

        Assert.IsFalse(source.IsRunning);
    }
}
