using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 拉取候选值（<c>fields[].choices</c>）前的落盘只校验其它字段：
/// 被拉取的字段允许为空，否则「音色必填」会把「拉取音色」自己拦死；
/// 被跳过的字段其空值不得写盘，页面「保存」的完整校验保持不变。
/// </summary>
[TestClass]
public sealed class ProviderChoicesFetchTests
{
    private const string RealtimeId = "rt";

    [TestMethod]
    public async Task 被拉取字段为空不拦截拉取()
    {
        var (providers, cli, store) = await CreateAsync();

        var voiceRow = providers.Groups.SelectMany(g => g.Rows).Single(r => r.Key == "voiceId");
        Assert.AreEqual(0, voiceRow.Options.Count, "空值不造空白候选");
        Assert.AreEqual(string.Empty, voiceRow.Text, "首次使用时音色为空");
        Assert.IsFalse(voiceRow.Validate(), "空音色必须校验失败");
        Assert.AreEqual("至少 1 个字符", voiceRow.Error);
        await FetchAsync(providers);

        Assert.AreEqual(2, store.Writes.Count, "拉取前先把其它字段落盘，拉取后再写名称对照表");
        Assert.IsTrue(cli.Calls.Contains("voices"), "拉取命令必须真正执行");
        Assert.AreEqual(ProviderSettingsText.ChoicesFetched(2), providers.StatusText);
        Assert.IsFalse(providers.StatusFailed);
    }

    [TestMethod]
    public async Task 跳过的字段空值不写盘()
    {
        var (providers, _, store) = await CreateAsync();

        await FetchAsync(providers);

        // 拉取流程会写盘两次：先把表单值落盘（子进程才能读到最新配置），拉取成功后再写名称对照表。
        var written = store.Writes[0];
        Assert.IsFalse(written.ContainsKey("voiceId"), "音色为空时不得把空值写进配置");
        Assert.AreEqual("k", written["apiKey"], "其它字段照常写盘");
    }

    [TestMethod]
    public async Task 其它必填字段为空仍拦截拉取()
    {
        var (providers, cli, _) = await CreateAsync(apiKey: string.Empty);

        await FetchAsync(providers);

        Assert.AreEqual(0, cli.Calls.Count, "其它字段校验失败时不得执行拉取命令");
        Assert.IsTrue(providers.StatusFailed);
        StringAssert.Contains(providers.StatusText, "API Key");
    }

    [TestMethod]
    public async Task 完整保存时必填的候选字段为空仍然校验失败()
    {
        var (providers, _, _) = await CreateAsync();

        var committed = providers.CommitDraft();

        Assert.IsFalse(committed.Succeeded);
        Assert.IsTrue(providers.StatusFailed);
        StringAssert.Contains(providers.StatusText, "音色");
    }

    private static async Task FetchAsync(ProviderSettingsViewModel providers)
    {
        var fetch = providers.Groups.SelectMany(g => g.Rows).Single(r => r.Key == "voiceId").FetchChoicesCommand;
        Assert.IsNotNull(fetch, "声明了 choices 的行必须注入拉取命令");
        await fetch.ExecuteAsync(null);
    }

    private static async Task<(ProviderSettingsViewModel Providers, RecordingCli Cli, RecordingStore Store)> CreateAsync(
        string apiKey = "k")
    {
        var descriptor = new ProviderDescriptor
        {
            Id = RealtimeId,
            Name = RealtimeId,
            Version = "1.0.0",
            Slot = ProviderSlot.Realtime,
            DirectoryPath = Path.Combine(Path.GetTempPath(), "speechs", RealtimeId),
            Runtimes = [],
            Capabilities = new ProviderCapabilities(),
            Fields =
            [
                new ProviderField
                {
                    Key = "apiKey",
                    Label = "API Key",
                    Type = ProviderFieldType.String,
                    Required = true,
                },
                new ProviderField
                {
                    Key = "voiceId",
                    Label = "音色",
                    Type = ProviderFieldType.String,
                    Required = true,
                    Default = JsonSerializer.SerializeToElement(string.Empty),
                    Constraints = new ProviderFieldConstraints { MinLength = 1, MaxLength = 128 },
                    Choices = new ProviderFieldChoices { Command = "voices", Label = "拉取音色" },
                },
            ],
            Commands =
            [
                new ProviderCommand { Name = "voices", Label = "拉取音色", TimeoutMs = 1000, Args = [] },
            ],
        };

        var settings = new JsonAppSettings(
            Path.Combine(Path.GetTempPath(), "sayinput-choices-tests", Guid.NewGuid().ToString("N"), "config.json"),
            migrators: [],
            NullLogger<JsonAppSettings>.Instance);
        await settings.SaveAsync(settings.Current with
        {
            Assistant = new AssistantOptions { Enabled = true },
            Provider = settings.Current.Provider.WithActive(ProviderSlot.Realtime, RealtimeId),
        }, CancellationToken.None);

        var cli = new RecordingCli();
        var store = new RecordingStore();
        var providers = new ProviderSettingsViewModel(new SingleRegistry(descriptor), store, cli, new FakeStream(), settings);
        providers.Refresh();
        Assert.AreEqual(RealtimeId, providers.Selected?.Id);

        for (var wait = 0; wait < 200 && providers.Groups.Count == 0; wait++)
        {
            await Task.Delay(20);
        }

        Assert.IsTrue(providers.Groups.Count > 0, "表单加载完成后才有字段行");
        providers.Groups.SelectMany(g => g.Rows).Single(r => r.Key == "apiKey").Text = apiKey;
        return (providers, cli, store);
    }

    private sealed class SingleRegistry(ProviderDescriptor descriptor) : IProviderRegistry
    {
        public IReadOnlyList<RegisteredProvider> Scan() =>
            [new() { Descriptor = descriptor, Availability = ProviderAvailability.Available }];

        public IReadOnlyList<RegisteredProvider> Providers => Scan();

        public ProviderDescriptor? Active(ProviderSlot slot) => null;

        public void SetActive(ProviderSlot slot, string? providerId)
        {
        }
    }

    private sealed class RecordingStore : IProviderConfigStore
    {
        public List<IReadOnlyDictionary<string, object?>> Writes { get; } = [];

        public ProviderConfigSnapshot Read(ProviderDescriptor provider) =>
            new() { Values = new Dictionary<string, object?>(), Existed = true };

        public bool TryWrite(ProviderDescriptor provider, IReadOnlyDictionary<string, object?> values, out string? error)
        {
            error = null;
            Writes.Add(values);
            return true;
        }

        public string GetConfigPath(ProviderDescriptor provider) => Path.Combine(provider.DirectoryPath, "config.json");
    }

    private sealed class RecordingCli : IProviderCliRunner
    {
        public List<string> Calls { get; } = [];

        public Task<ProviderCommandResult> RunAsync(
            ProviderDescriptor provider,
            ProviderCommand command,
            string? value = null,
            IProgress<int>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Calls.Add(command.Name);
            return Task.FromResult(new ProviderCommandResult
            {
                Ok = true,
                ExitCode = 0,
                Message = "已获取音色列表",
                Choices =
                [
                    new ProviderEnumOption { Value = "v1", Label = "音色一" },
                    new ProviderEnumOption { Value = "v2", Label = "音色二" },
                ],
            });
        }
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
}
