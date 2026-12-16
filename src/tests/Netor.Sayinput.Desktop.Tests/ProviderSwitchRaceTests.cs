using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 快速连续切换供应商时，先发起、后返回的配置读取不得覆盖当前所选供应商的表单：
/// 否则上一家的 API Key 会留在输入框里，看起来像两家「密钥一样」。
/// </summary>
[TestClass]
public sealed class ProviderSwitchRaceTests
{
    private const string Moss = "moss-live-realtime";
    private const string Qwen = "qwen-realtime";

    [TestMethod]
    public async Task 后到的旧供应商读取不覆盖当前表单()
    {
        var store = new SlowStore();
        var providers = new ProviderSettingsViewModel(new TwoRegistry(), store, new FakeCli(), new FakeStream(), CreateSettings());
        providers.Refresh();

        // 先选 Moss（它的读取被故意挂起），再选 Qwen（立即返回）。
        providers.Selected = providers.Providers.Single(p => p.Id == Moss);
        providers.Selected = providers.Providers.Single(p => p.Id == Qwen);
        await WaitGroupsAsync(providers);
        var qwenKey = providers.Groups.SelectMany(g => g.Rows).Single(r => r.Key == "apiKey").Text;

        // 现在放行 Moss 的读取，等它完成。
        store.ReleaseMoss();
        await Task.Delay(300);

        Assert.AreEqual(Qwen, providers.Selected?.Id);
        Assert.AreEqual("qwen-key", qwenKey, "切换完成后应显示千问的 Key");
        Assert.AreEqual(
            "qwen-key",
            providers.Groups.SelectMany(g => g.Rows).Single(r => r.Key == "apiKey").Text,
            "后到的 Moss 读取不得把表单覆盖成 Moss 的 Key");
    }

    private static async Task WaitGroupsAsync(ProviderSettingsViewModel providers)
    {
        for (var i = 0; i < 200 && providers.Groups.Count == 0; i++)
        {
            await Task.Delay(20);
        }
    }

    private static JsonAppSettings CreateSettings()
    {
        var settings = new JsonAppSettings(
            Path.Combine(Path.GetTempPath(), "sayinput-switch-tests", Guid.NewGuid().ToString("N"), "config.json"),
            migrators: [],
            NullLogger<JsonAppSettings>.Instance);
        settings.SaveAsync(settings.Current with
        {
            Assistant = new AssistantOptions { Enabled = true },
            Provider = settings.Current.Provider.WithActive(ProviderSlot.Realtime, Moss),
        }, CancellationToken.None).GetAwaiter().GetResult();
        return settings;
    }

    private sealed class SlowStore : IProviderConfigStore
    {
        private readonly TaskCompletionSource _mossGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ReleaseMoss() => _mossGate.TrySetResult();

        public ProviderConfigSnapshot Read(ProviderDescriptor provider)
        {
            if (provider.Id == Moss)
            {
                _mossGate.Task.Wait();
                return new ProviderConfigSnapshot { Values = new Dictionary<string, object?> { ["apiKey"] = "moss-key" }, Existed = true };
            }

            return new ProviderConfigSnapshot { Values = new Dictionary<string, object?> { ["apiKey"] = "qwen-key" }, Existed = true };
        }

        public bool TryWrite(ProviderDescriptor provider, IReadOnlyDictionary<string, object?> values, out string? error)
        {
            error = null;
            return true;
        }

        public string GetConfigPath(ProviderDescriptor provider) => Path.Combine(provider.DirectoryPath, "config.json");
    }

    private sealed class TwoRegistry : IProviderRegistry
    {
        public IReadOnlyList<RegisteredProvider> Scan() =>
        [
            new() { Descriptor = Descriptor(Moss), Availability = ProviderAvailability.Available },
            new() { Descriptor = Descriptor(Qwen), Availability = ProviderAvailability.Available },
        ];

        public IReadOnlyList<RegisteredProvider> Providers => Scan();

        public ProviderDescriptor? Active(ProviderSlot slot) => null;

        public void SetActive(ProviderSlot slot, string? providerId)
        {
        }
    }

    private sealed class FakeCli : IProviderCliRunner
    {
        public Task<ProviderCommandResult> RunAsync(
            ProviderDescriptor provider,
            ProviderCommand command,
            string? value = null,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProviderCommandResult { Ok = true, ExitCode = 0, Message = string.Empty });
    }

    private sealed class FakeStream : ISpeechStreamClient
    {
        public ProcessState State => ProcessState.Stopped;

        public string? StatusMessage => null;

        public Task StartAsync(ProviderDescriptor provider, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public IAsyncEnumerable<SpeechStreamEvent> StreamAsync(
            SpeechSessionOptions options,
            IAsyncEnumerable<ReadOnlyMemory<byte>> audio,
            CancellationToken cancellationToken) =>
            AsyncEnumerable.Empty<SpeechStreamEvent>();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static ProviderDescriptor Descriptor(string id) => new()
    {
        Id = id,
        Name = id,
        Version = "1.0.0",
        Slot = ProviderSlot.Realtime,
        DirectoryPath = Path.Combine(Path.GetTempPath(), "speechs", id),
        Runtimes = [],
        Capabilities = new ProviderCapabilities(),
        Fields = [new ProviderField { Key = "apiKey", Label = "API Key", Type = ProviderFieldType.String }],
    };
}
