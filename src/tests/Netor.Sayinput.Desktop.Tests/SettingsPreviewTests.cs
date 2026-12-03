using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Desktop.ViewModels;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 设置页试听的交互契约。回归背景：只显示“试听结束”会让失败的试听看起来像成功了，
/// 用户会去查音量而不是查后端；关掉播报后点试听则必须明确说“开关关着”。
/// </summary>
[TestClass]
public sealed class SettingsPreviewTests
{
    [TestMethod]
    public async Task 默认有预填文字()
    {
        var viewModel = Create(new RecordingSpeech());

        Assert.AreEqual(SettingLabels.PreviewDefaultText, viewModel.PreviewText);
        Assert.IsTrue(viewModel.HasSpeech, "注入了播报服务就该显示试听行");
    }

    [TestMethod]
    public async Task 试听成功时不留失败提示()
    {
        var speech = new RecordingSpeech { Result = true };
        var viewModel = Create(speech);

        await viewModel.PreviewAsync();

        Assert.AreEqual(1, speech.Calls);
        Assert.IsFalse(viewModel.PreviewFailed, "出声了不该显示失败");
        Assert.IsTrue(viewModel.HasPreviewMessage, "出声后要报实际生效的后端，否则用户不知道选择有没有生效");
        Assert.IsFalse(viewModel.Previewing, "结束后必须退出播放中状态");
    }

    [TestMethod]
    public async Task 试听没出声时明确提示()
    {
        var speech = new RecordingSpeech { Result = false };
        var viewModel = Create(speech);

        await viewModel.PreviewAsync();

        Assert.IsTrue(viewModel.PreviewFailed);
        Assert.AreEqual(SettingLabels.PreviewFailed, viewModel.PreviewMessage);
    }

    /// <summary>草稿里的语速与后端要跟着一起送过去，否则试听听不出刚拖的语速、也换不了后端。</summary>
    [TestMethod]
    public async Task 试听用的是草稿语速()
    {
        var speech = new RecordingSpeech { Result = true };
        var viewModel = Create(speech);
        viewModel.Draft.SpeechRate = 1.75;

        await viewModel.PreviewAsync();

        Assert.AreEqual(1.75, speech.LastOptions!.Rate, 0.001);
        Assert.IsFalse(speech.LastOptions.Cache, "试听不得写缓存");
    }

    /// <summary>回归：合成后端下拉改了却没传给试听，试哪一项都是同一个声音，用户会以为选项坏了。</summary>
    [TestMethod]
    public async Task 试听把草稿后端一起送过去()
    {
        var speech = new RecordingSpeech { Result = true };
        var viewModel = Create(speech);
        viewModel.Draft.SpeechBackend = "WindowsSapi";

        await viewModel.PreviewAsync();

        Assert.AreEqual("WindowsSapi", speech.LastOptions!.Backend, "草稿选的合成后端必须传给试听");
    }

    /// <summary>出声后要报实际后端：选了会降级的选项时，用户必须知道最终用的是哪个。</summary>
    [TestMethod]
    public async Task 出声后显示实际后端()
    {
        var speech = new RecordingSpeech { Result = true, Backend = "WindowsSapi" };
        var viewModel = Create(speech);

        await viewModel.PreviewAsync();

        StringAssert.Contains(viewModel.PreviewMessage, "Windows 系统语音");
        Assert.IsTrue(viewModel.PreviewSucceeded, "成功提示要用中灰色而不是危险色");
    }

    [TestMethod]
    public async Task 播报开关关着时不调用合成并发提示()
    {
        var speech = new RecordingSpeech { Result = true };
        var viewModel = Create(speech);
        viewModel.Draft.TtsEnabled = false;

        await viewModel.PreviewAsync();

        Assert.AreEqual(0, speech.Calls, "开关关着不该出声");
        Assert.IsTrue(viewModel.PreviewFailed);
        Assert.IsFalse(viewModel.PreviewSucceeded, "失败提示不能同时被当成成功提示");
        Assert.AreEqual(SettingLabels.PreviewDisabled, viewModel.PreviewMessage);
    }

    [TestMethod]
    public async Task 空文字不发请求并提示()
    {
        var speech = new RecordingSpeech { Result = true };
        var viewModel = Create(speech);
        viewModel.PreviewText = "   ";

        await viewModel.PreviewAsync();

        Assert.AreEqual(0, speech.Calls);
        Assert.AreEqual(SettingLabels.PreviewEmptyText, viewModel.PreviewMessage);
    }

    /// <summary>改了文字要清掉上一次的提示，否则“请先输入”会一直挂着。</summary>
    [TestMethod]
    public async Task 修改文字后清掉旧提示()
    {
        var viewModel = Create(new RecordingSpeech { Result = false });
        await viewModel.PreviewAsync();
        Assert.IsTrue(viewModel.HasPreviewMessage);

        viewModel.PreviewText = "新的文字";

        Assert.IsFalse(viewModel.HasPreviewMessage);
    }

    /// <summary>没注入播报服务时不显示试听行，避免点了没反应。</summary>
    [TestMethod]
    public void 没注入播报服务时不显示试听行()
    {
        var viewModel = Create(speech: null);

        Assert.IsFalse(viewModel.HasSpeech);
    }

    private static SettingsViewModel Create(RecordingSpeech? speech) =>
        new(
            new MemorySettings(),
            new NoopSource(),
            new NoopHotkey(),
            new NoopAutostart(),
            new NoopProbe(),
            new AppOptions().Asr,
            host: null,
            new NoopTerms(),
            speech: speech);

    private sealed class RecordingSpeech : ISpeechService
    {
        public bool Result { get; init; }

        /// <summary>实际出声的后端名，模拟合成链降级后的真实落点。</summary>
        public string Backend { get; init; } = "Edge";

        public int Calls { get; private set; }

        public SynthesisOptions? LastOptions { get; private set; }

        public bool IsEnabled { get; set; } = true;

        public void Enqueue(string text, CuePriority priority = CuePriority.Normal)
        {
        }

        public Task SpeakAsync(string text, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<PreviewResult> PreviewAsync(
            string text,
            SynthesisOptions options,
            CancellationToken cancellationToken)
        {
            Calls++;
            LastOptions = options;
            return Task.FromResult(Result ? new PreviewResult(true, Backend) : PreviewResult.Silent);
        }

        public Task PreloadAsync(IEnumerable<string> texts, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public void CancelAll()
        {
        }
    }

    private sealed class MemorySettings : IAppSettings
    {
        public AppOptions Current { get; private set; } = new();

        public event EventHandler<AppOptions>? Changed;

        public AppOptions Reload() => Current;

        public Task SaveAsync(AppOptions options, CancellationToken ct)
        {
            Current = options;
            Changed?.Invoke(this, options);
            return Task.CompletedTask;
        }
    }

    private sealed class NoopSource : IAudioSource
    {
        public bool IsRunning => false;

        public string? ActiveDeviceId => null;

        public IReadOnlyList<AudioDevice> EnumerateDevices() => [];

        public Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct) =>
            Task.CompletedTask;

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class NoopHotkey : IGlobalHotkey
    {
        public event EventHandler? AvailabilityChanged
        {
            add { }
            remove { }
        }

        public event EventHandler<HotkeyChordCapturedEventArgs>? ChordCaptured
        {
            add { }
            remove { }
        }

        public HotkeyAvailability Availability => HotkeyAvailability.Ready;

        public string? UnavailableReason => null;

        public string StatusText => string.Empty;

        public bool CanOpenPermissionSettings => false;

        public void OpenPermissionSettings()
        {
        }

        public Task RunAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void ArmChordCapture()
        {
        }
    }

    private sealed class NoopAutostart : IAutostart
    {
        public AutostartApplyResult Apply(bool enabled) => AutostartApplyResult.Ok();
    }

    private sealed class NoopProbe : IComputeDeviceProbe
    {
        public IReadOnlyList<GpuDeviceInfo> Enumerate() => [];
    }

    private sealed class NoopTerms : IStaticTermStore
    {
        public Task<StaticTermDocument> ReadAsync(CancellationToken ct) =>
            Task.FromResult(new StaticTermDocument());

        public Task<StaticTermWriteResult> SaveAsync(string editorText, CancellationToken ct) =>
            Task.FromResult(new StaticTermWriteResult());
    }
}
