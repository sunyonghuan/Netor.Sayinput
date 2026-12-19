using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 供应商子进程重启失败的新基线（05 §6.2）：保存必须报 <see cref="SettingsViewModel.SaveFailed"/>，
/// 不得触发 <see cref="SettingsViewModel.SaveSucceeded"/>；重启意图保留在同页，再次保存会重试，
/// 重试成功后 <see cref="SettingsViewModel.SaveFailed"/> 为 false。设备 / 自启 / 静态热词任一步失败都不重启。
/// </summary>
public sealed partial class ProviderSlotSaveTests
{
    /// <summary>子进程启动异常：保存报失败、不报成功，只重启一次；同页再次保存重试成功。</summary>
    [TestMethod]
    public async Task Save_RestartThrows_ReportsFailureAndRetriesOnNextSaveAsync()
    {
        var settings = await CreateSlotSettingsAsync(assistantEnabled: false);
        var store = new SlotFieldStore();
        var stream = new FakeStream { ThrowOnStart = true };
        var (page, providers) = OpenWithStream(settings, store, stream);
        int succeeded = 0;
        page.SaveSucceeded += (_, _) => succeeded++;

        // 同页改选听写供应商：这是产生重启意图的入口，保存后必须带新配置重启子进程。
        ChangeAsrSelection(providers, OtherAsrId);
        await page.SaveCommand.ExecuteAsync(null);

        Assert.IsTrue(page.SaveFailed, "子进程启动异常必须报保存失败");
        Assert.AreEqual(0, succeeded, "重启失败不得触发保存成功提示");
        Assert.AreEqual(1, stream.StartCount, "第一次保存只应尝试重启一次");
        Assert.AreEqual(OtherAsrId, settings.Current.Provider.ActiveFor(ProviderSlot.Asr), "主配置已落盘，新选择必须保留");

        // 替身恢复为可就绪：同一页不做任何改动再次保存，应凭保留的重启意图重试并成功。
        stream.ThrowOnStart = false;
        await page.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(page.SaveFailed, page.SaveErrorMessage);
        Assert.AreEqual(1, succeeded, "重试成功后保存成功提示只触发一次");
        Assert.AreEqual(2, stream.StartCount, "同页再次保存必须重试重启，且只再重启一次");
        Assert.AreEqual(ProcessState.Ready, stream.State);
        Assert.AreEqual(OtherAsrId, settings.Current.Provider.ActiveFor(ProviderSlot.Asr));
    }

    /// <summary>子进程启动后未报告 Ready：同样按重启失败处理，意图保留可重试。</summary>
    [TestMethod]
    public async Task Save_RestartNotReady_ReportsFailureAndRetriesOnNextSaveAsync()
    {
        var settings = await CreateSlotSettingsAsync(assistantEnabled: false);
        var store = new SlotFieldStore();
        var stream = new FakeStream { NextState = ProcessState.Warming, StatusMessage = "warming" };
        var (page, providers) = OpenWithStream(settings, store, stream);
        int succeeded = 0;
        page.SaveSucceeded += (_, _) => succeeded++;

        ChangeAsrSelection(providers, OtherAsrId);
        await page.SaveCommand.ExecuteAsync(null);

        Assert.IsTrue(page.SaveFailed, "子进程启动后非 Ready 必须报保存失败");
        Assert.AreEqual(0, succeeded, "重启失败不得触发保存成功提示");
        Assert.AreEqual(1, stream.StartCount, "第一次保存只应尝试重启一次");
        Assert.AreEqual(ProviderSettingsText.SubprocessNotReady("warming"), providers.StatusText,
            "重启失败原因应写进供应商区状态行");

        // 只把替身改为就绪，页面草稿不再变化：再次保存仍应重试重启。
        stream.NextState = ProcessState.Ready;
        stream.StatusMessage = null;
        await page.SaveCommand.ExecuteAsync(null);

        Assert.IsFalse(page.SaveFailed, page.SaveErrorMessage);
        Assert.AreEqual(1, succeeded, "重试成功后保存成功提示只触发一次");
        Assert.AreEqual(2, stream.StartCount, "同页再次保存必须重试重启，且只再重启一次");
        Assert.AreEqual(ProviderSettingsText.SubprocessReady, providers.StatusText);
        Assert.IsFalse(providers.StatusFailed);
    }

    /// <summary>输入设备切换失败：保存报失败，且不重启供应商子进程。</summary>
    [TestMethod]
    public async Task Save_DeviceSwitchFails_ReportsFailureWithoutRestartAsync()
    {
        var settings = await CreateSlotSettingsAsync(assistantEnabled: false);
        var store = new SlotFieldStore();
        var stream = new FakeStream();
        var capture = new ThrowingCapture();
        var (page, providers) = OpenWithStream(settings, store, stream, capture);
        int succeeded = 0;
        page.SaveSucceeded += (_, _) => succeeded++;

        // 先制造重启意图，否则「没重启」只是因为本来就不需要重启，断言没有区分度。
        ChangeAsrSelection(providers, OtherAsrId);
        page.Draft.InputDevice = "mic-9";
        await page.SaveCommand.ExecuteAsync(null);

        Assert.IsTrue(page.DeviceSwitchFailed);
        Assert.IsTrue(page.SaveFailed, "设备切换失败必须报保存失败");
        Assert.AreEqual(0, succeeded, "设备切换失败不得触发保存成功提示");
        Assert.AreEqual(0, stream.StartCount, "设备切换失败时不得重启供应商子进程");
        Assert.AreEqual("mic-9", settings.Current.Audio.InputDevice, "主配置已落盘，用户的选择必须保留");
    }

    private static (SettingsViewModel Page, ProviderSettingsViewModel Providers) OpenWithStream(
        IAppSettings settings, SlotFieldStore store, FakeStream stream, IAudioCapture? capture = null)
    {
        var providers = new ProviderSettingsViewModel(
            new SlotFieldRegistry(), store, new FakeCli(), stream, settings);
        var page = new SettingsViewModel(settings, new NoopSource(), new NoopHotkey(), new NoopAutostart(),
            new NoopProbe(), settings.Current.Asr, host: null, new NoopTerms(), providers: providers, models: null,
            capture: capture);
        return (page, providers);
    }

    /// <summary>切换设备即抛错的采集替身，用于构造「主配置已保存但设备切换失败」。</summary>
    private sealed class ThrowingCapture : IAudioCapture
    {
        public bool IsRunning => true;

        public bool PttGate { get; set; }

        public bool KeywordSpottingEnabled { get; set; }

        public bool ContinuousUplinkEnabled { get; set; }

        public IReadOnlyList<AudioDevice> EnumerateDevices() => [new("mic-1", "麦克风 1", true)];

        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

        public Task SwitchDeviceAsync(string? deviceId, CancellationToken ct) =>
            throw new AudioDeviceUnavailableException("设备已移除。", new InvalidOperationException("test"));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
