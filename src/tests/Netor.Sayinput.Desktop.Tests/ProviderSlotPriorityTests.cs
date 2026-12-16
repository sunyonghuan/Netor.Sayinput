using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 听写与实时两个槽位同时有选择时（切到助理模式后的常态），供应商下拉应优先显示听写槽位，
/// 与「当前引擎：语音供应商」的听写语义一致；不能停在实时供应商上让人误以为听写引擎换了人。
/// </summary>
[TestClass]
public sealed class ProviderSlotPriorityTests
{
    private const string AsrId = "dicta";
    private const string RealtimeId = "echo";

    [TestMethod]
    public async Task 两个槽位并存时下拉优先显示听写供应商()
    {
        var settings = CreateSettings();
        await settings.SaveAsync(settings.Current with
        {
            Asr = settings.Current.Asr with { Engine = AsrEngineKind.Provider },
            Assistant = new AssistantOptions { Enabled = true },
            Provider = settings.Current.Provider
                .WithActive(ProviderSlot.Asr, AsrId)
                .WithActive(ProviderSlot.Realtime, RealtimeId),
        }, CancellationToken.None);

        var providers = new ProviderSettingsViewModel(new TwoRegistry(), new FakeStore(), new FakeCli(), new FakeStream(), settings);
        providers.Refresh();

        Assert.AreEqual(AsrId, providers.Selected?.Id, "两个槽位都有选择时应显示听写供应商");
        Assert.AreEqual(ProviderSlot.Asr, providers.SelectedSlot);
        Assert.AreEqual("provider.active.asr", providers.ActiveKeyText);
    }

    private static JsonAppSettings CreateSettings()
    {
        var settings = new JsonAppSettings(
            Path.Combine(Path.GetTempPath(), "sayinput-priority-tests", Guid.NewGuid().ToString("N"), "config.json"),
            migrators: [],
            NullLogger<JsonAppSettings>.Instance);
        settings.SaveAsync(settings.Current with { Assistant = new AssistantOptions { Enabled = true } }, CancellationToken.None)
            .GetAwaiter().GetResult();
        return settings;
    }

    private sealed class TwoRegistry : IProviderRegistry
    {
        public IReadOnlyList<RegisteredProvider> Scan() =>
        [
            new() { Descriptor = Descriptor(RealtimeId, ProviderSlot.Realtime), Availability = ProviderAvailability.Available },
            new() { Descriptor = Descriptor(AsrId, ProviderSlot.Asr), Availability = ProviderAvailability.Available },
        ];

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
