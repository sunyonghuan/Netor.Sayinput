using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 供应商草稿提交：实时供应商在助理开启或关闭时都允许保存。
/// realtime 选择不会被配置自愈清空，同一次保存里既打开助理又选实时供应商也不再有先后依赖。
/// </summary>
[TestClass]
public sealed class ProviderCommitDraftTests
{
    [TestMethod]
    public async Task 助理将开启时选实时供应商放行()
    {
        var settings = CreateSettings(assistantEnabled: false);
        var providers = CreateProviders(settings);

        providers.Selected = providers.Providers.Single(p => p.Id == RealtimeId);

        var committed = providers.CommitDraft(assistantWillBeEnabled: true);

        Assert.IsTrue(committed.Succeeded, committed.Error);
        Assert.AreEqual(RealtimeId, committed.ProviderId);
    }

    [TestMethod]
    public async Task 助理保持关闭时选实时供应商照常保存()
    {
        var settings = CreateSettings(assistantEnabled: false);
        var providers = CreateProviders(settings);

        providers.Selected = providers.Providers.Single(p => p.Id == RealtimeId);

        // realtime 选择不再因助理关闭被自愈清空，前置拒绝校验已移除：配置应允许保存并被原样保留。
        var committed = providers.CommitDraft(assistantWillBeEnabled: false);

        Assert.IsTrue(committed.Succeeded, committed.Error);
        Assert.AreEqual(RealtimeId, committed.ProviderId);
    }

    [TestMethod]
    public async Task 无参重载沿用已落盘的助理开关()
    {
        var settings = CreateSettings(assistantEnabled: true);
        var providers = CreateProviders(settings);

        providers.Selected = providers.Providers.Single(p => p.Id == RealtimeId);

        var committed = providers.CommitDraft();

        Assert.IsTrue(committed.Succeeded, committed.Error);
    }

    private const string RealtimeId = "echo";

    private static JsonAppSettings CreateSettings(bool assistantEnabled)
    {
        var settings = new JsonAppSettings(
            Path.Combine(Path.GetTempPath(), "sayinput-commit-tests", Guid.NewGuid().ToString("N"), "config.json"),
            migrators: [],
            NullLogger<JsonAppSettings>.Instance);
        settings.SaveAsync(settings.Current with
        {
            Assistant = new AssistantOptions { Enabled = assistantEnabled },
        }, CancellationToken.None).GetAwaiter().GetResult();
        return settings;
    }

    private static ProviderSettingsViewModel CreateProviders(JsonAppSettings settings)
    {
        var providers = new ProviderSettingsViewModel(new FakeRegistry(), new FakeStore(), new FakeCli(), new FakeStream(), settings);
        providers.Refresh();
        return providers;
    }

    private sealed class FakeRegistry : IProviderRegistry
    {
        public IReadOnlyList<RegisteredProvider> Scan() =>
            [new() { Descriptor = Descriptor(RealtimeId, ProviderSlot.Realtime), Availability = ProviderAvailability.Available }];

        public IReadOnlyList<RegisteredProvider> Providers => Scan();

        public ProviderDescriptor? Active(ProviderSlot slot) => null;

        public void SetActive(ProviderSlot slot, string? providerId)
        {
        }
    }

    private sealed class FakeStore : IProviderConfigStore
    {
        public ProviderConfigSnapshot Read(ProviderDescriptor provider) =>
            new() { Values = new Dictionary<string, object?>(), Existed = true };

        public bool TryWrite(ProviderDescriptor provider, IReadOnlyDictionary<string, object?> values, out string? error)
        {
            error = null;
            return true;
        }

        public string GetConfigPath(ProviderDescriptor provider) => Path.Combine(provider.DirectoryPath, "config.json");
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

    private static ProviderDescriptor Descriptor(string id, ProviderSlot slot) => new()
    {
        Id = id,
        Name = id,
        Version = "1.0.0",
        Slot = slot,
        DirectoryPath = Path.Combine(Path.GetTempPath(), "speechs", id),
        Runtimes = [],
        Capabilities = new ProviderCapabilities(),
        Fields = [],
    };
}
