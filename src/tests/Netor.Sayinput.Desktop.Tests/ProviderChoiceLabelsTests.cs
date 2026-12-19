using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Desktop.Settings;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Desktop.Tests;

/// <summary>
/// 音色名称对照表（provider config.json 保留键 <c>_choiceLabels</c>）的写入与还原（05 §5.5）：
/// 拉取候选后把 {字段:{id:名称}} 写盘，重启加载时用它把 id 还原成显示名，查不到回落为 id。
/// </summary>
[TestClass]
public sealed class ProviderChoiceLabelsTests
{
    private const string RealtimeId = "rt";

    [TestMethod]
    public void TryResolve_对照表命中_返回名称()
    {
        var raw = Labels(("voiceId", [("v1", "音色一")]));

        var label = ProviderChoiceLabels.TryResolve(raw, "voiceId", "v1");

        Assert.AreEqual("音色一", label);
    }

    [TestMethod]
    public void TryResolve_对照表缺失或id不存在_返回null()
    {
        var emptyObject = JsonSerializer.SerializeToElement(new Dictionary<string, object?>());
        var populated = Labels(("voiceId", [("v1", "音色一")]));

        Assert.IsNull(ProviderChoiceLabels.TryResolve(null, "voiceId", "v1"), "保留键缺失时不得报错");
        Assert.IsNull(ProviderChoiceLabels.TryResolve(emptyObject, "voiceId", "v1"), "对照表为空对象时查不到");
        Assert.IsNull(ProviderChoiceLabels.TryResolve(populated, "voiceId", "v9"), "id 不在表中时查不到");
    }

    [TestMethod]
    public void Merge_保留其它字段表_只替换本字段()
    {
        var existing = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["apiKey"] = "k",
            ["endpoint"] = "wss://example",
            [ProviderChoiceLabels.Key] = Labels(("otherField", [("x", "X")]), ("voiceId", [("old", "旧音色")])),
        };

        var merged = ProviderChoiceLabels.Merge(existing, "voiceId", [Choice("v1", "音色一")]);

        var tables = Assert.IsInstanceOfType<JsonElement>(merged[ProviderChoiceLabels.Key]);
        Assert.AreEqual(JsonValueKind.Object, tables.ValueKind);
        Assert.AreEqual("X", ProviderChoiceLabels.TryResolve(tables, "otherField", "x"), "其它字段的表必须原样保留");
        Assert.AreEqual("音色一", ProviderChoiceLabels.TryResolve(tables, "voiceId", "v1"), "本字段的表写入新候选");
        Assert.IsNull(ProviderChoiceLabels.TryResolve(tables, "voiceId", "old"), "本字段的旧表应被整体替换");
        Assert.AreEqual("k", merged["apiKey"], "其它配置键保持不变");
        Assert.AreEqual("wss://example", merged["endpoint"], "其它配置键保持不变");

        // 入参不得被改写：existing 里的旧表与键数要原样留给调用方。
        var original = Assert.IsInstanceOfType<JsonElement>(existing[ProviderChoiceLabels.Key]);
        Assert.AreEqual("旧音色", ProviderChoiceLabels.TryResolve(original, "voiceId", "old"), "Merge 不得改写入参字典里的保留键");
        Assert.AreEqual(3, existing.Count, "Merge 不得往入参字典增删键");
    }

    [TestMethod]
    public async Task 拉取后_对照表写入配置()
    {
        var (providers, _, store) = await CreateAsync();

        await FetchAsync(providers);

        // 拉取流程写盘两次：第 1 次写表单值，第 2 次写名称对照表；按内容筛选，不依赖索引。
        var withLabels = store.Writes.Where(w => w.ContainsKey(ProviderChoiceLabels.Key)).ToArray();
        Assert.AreEqual(1, withLabels.Length, "拉取后应恰好写入一次名称对照表");
        var tables = Assert.IsInstanceOfType<JsonElement>(withLabels[0][ProviderChoiceLabels.Key]);
        Assert.AreEqual("音色一", ProviderChoiceLabels.TryResolve(tables, "voiceId", "v1"), "对照表须含 v1 → 音色一");
        Assert.AreEqual("音色二", ProviderChoiceLabels.TryResolve(tables, "voiceId", "v2"), "同次拉取的其它候选也要写入");
    }

    [TestMethod]
    public void 启动加载_对照表还原名称()
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["voiceId"] = "v1",
            [ProviderChoiceLabels.Key] = Labels(("voiceId", [("v1", "音色一")])),
        };

        var row = BuildVoiceRow(values);

        Assert.AreEqual(1, row.Options.Count);
        Assert.AreEqual("v1", row.Options[0].Value, "显示名只是标签，配置值仍是 id");
        Assert.AreEqual("音色一", row.Options[0].Label);
        Assert.AreEqual("v1", row.ReadValue() as string, "还原显示名不得改写存盘值");
    }

    [TestMethod]
    public void 启动加载_无对照表_回落为id()
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal) { ["voiceId"] = "v1" };

        var row = BuildVoiceRow(values);

        Assert.AreEqual(1, row.Options.Count);
        Assert.AreEqual("v1", row.Options[0].Value);
        Assert.AreEqual("v1", row.Options[0].Label, "无对照表时标签回落为 id");
    }

    private static ProviderEnumOption Choice(string value, string label) => new() { Value = value, Label = label };

    /// <summary>构造保留键读回磁盘时的形态：{fieldKey:{id:名称}} 的 JsonElement 对象。</summary>
    private static JsonElement Labels(params (string FieldKey, (string Id, string Label)[] Table)[] tables)
    {
        var raw = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var (fieldKey, table) in tables)
        {
            raw[fieldKey] = table.ToDictionary(item => item.Id, item => item.Label, StringComparer.Ordinal);
        }

        return JsonSerializer.SerializeToElement(raw);
    }

    private static ProviderFieldRow BuildVoiceRow(IReadOnlyDictionary<string, object?> values)
    {
        var field = new ProviderField
        {
            Key = "voiceId",
            Label = "音色",
            Type = ProviderFieldType.String,
            Required = true,
            Default = JsonSerializer.SerializeToElement(string.Empty),
            Constraints = new ProviderFieldConstraints { MinLength = 1, MaxLength = 128 },
            Choices = new ProviderFieldChoices { Command = "voices", Label = "拉取音色" },
        };

        return ProviderFormBuilder.Build([field], values).Single().Rows.Single();
    }

    private static async Task FetchAsync(ProviderSettingsViewModel providers)
    {
        var fetch = providers.Groups.SelectMany(g => g.Rows).Single(r => r.Key == "voiceId").FetchChoicesCommand;
        Assert.IsNotNull(fetch, "声明了 choices 的行必须注入拉取命令");
        await fetch.ExecuteAsync(null);
    }

    /// <summary>
    /// 与 <see cref="ProviderChoicesFetchTests"/> 同构的基座；那边的 RecordingStore / RecordingCli 是私有嵌套类，
    /// 跨文件无法复用，这里复制一份，保证本类的断言不依赖其它测试的内部实现。
    /// </summary>
    private static async Task<(ProviderSettingsViewModel Providers, RecordingCli Cli, RecordingStore Store)> CreateAsync()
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
            Path.Combine(Path.GetTempPath(), "sayinput-choice-labels-tests", Guid.NewGuid().ToString("N"), "config.json"),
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
        providers.Groups.SelectMany(g => g.Rows).Single(r => r.Key == "apiKey").Text = "k";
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
            CancellationToken cancellationToken) => AsyncEnumerable.Empty<SpeechStreamEvent>();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
