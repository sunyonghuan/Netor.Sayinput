using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Providers;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// <c>ProviderConfigStore</c>（执行单 S4、05 §7）。扁平 map、UTF-8 无 BOM、缺键取默认不回写、
/// 未知键保留、临时文件 + 原子替换。
/// </summary>
[TestClass]
public sealed class ProviderConfigStoreTests
{
    private string _directory = string.Empty;
    private ProviderDescriptor _provider = null!;

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine(Path.GetTempPath(), "sayinput-provider-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _provider = NewProvider(_directory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private ProviderConfigStore Create() =>
        new(ProviderPaths.Create(_directory, _directory), NullLogger<ProviderConfigStore>.Instance);

    private string ProviderDir => Path.Combine(_directory, "providers", _provider.Id);

    private string ConfigPath => Path.Combine(ProviderDir, "config.json");

    private static ProviderDescriptor NewProvider(string directoryPath) => new()
    {
        Id = "stub",
        Name = "桩供应商",
        Version = "0.1.0",
        DirectoryPath = directoryPath,
        Runtimes = [new ProviderRuntimeEntry { Rid = "win-x64", Entry = "win-x64/provider.exe" }],
        Capabilities = new ProviderCapabilities(),
        Fields =
        [
            new ProviderField { Key = "endpoint", Label = "地址", Type = ProviderFieldType.String, Default = Text("wss://a") },
            new ProviderField { Key = "timeout", Label = "超时", Type = ProviderFieldType.Int, Default = Number(30) },
            new ProviderField { Key = "enabled", Label = "启用", Type = ProviderFieldType.Bool, Default = Bool(true) },
            new ProviderField
            {
                Key = "mode",
                Label = "模式",
                Type = ProviderFieldType.Enum,
                Constraints = new ProviderFieldConstraints
                {
                    Options = [new ProviderEnumOption { Value = "delta", Label = "增量" }, new ProviderEnumOption { Value = "snapshot", Label = "快照" }],
                },
            },
            new ProviderField { Key = "words", Label = "热词", Type = ProviderFieldType.List, Default = Array("a", "b") },
        ],
    };

    private static JsonElement Text(string value) => JsonSerializer.SerializeToElement(value);

    private static JsonElement Number(long value) => JsonSerializer.SerializeToElement(value);

    private static JsonElement Bool(bool value) => JsonSerializer.SerializeToElement(value);

    private static JsonElement Array(params string[] value) => JsonSerializer.SerializeToElement(value);

    [TestMethod]
    public void 文件不存在时按manifest默认值生成并落盘()
    {
        var store = Create();

        var snapshot = store.Read(_provider);

        Assert.IsFalse(snapshot.Existed, "首次读取应标记文件原本不存在");
        Assert.IsFalse(snapshot.WasReset);
        Assert.AreEqual("wss://a", snapshot.Values["endpoint"]);
        Assert.AreEqual(30L, snapshot.Values["timeout"]);
        Assert.AreEqual(true, snapshot.Values["enabled"]);
        Assert.AreEqual("delta", snapshot.Values["mode"]);
        CollectionAssert.AreEqual(new[] { "a", "b" }, (string[])snapshot.Values["words"]!);
        Assert.IsTrue(File.Exists(ConfigPath), "首次使用应落盘一份配置");
    }

    [TestMethod]
    public void 空文件视为全部缺键且不写回()
    {
        Directory.CreateDirectory(ProviderDir);
        File.WriteAllText(ConfigPath, "{}");
        var before = File.ReadAllText(ConfigPath);

        var snapshot = Create().Read(_provider);

        Assert.IsTrue(snapshot.Existed);
        Assert.AreEqual("wss://a", snapshot.Values["endpoint"], "缺键取 manifest 默认值");
        Assert.AreEqual(before, File.ReadAllText(ConfigPath), "缺键不得写回文件（05 §7.2）");
    }

    [TestMethod]
    public void 缺键取默认且保留用户已写值()
    {
        Directory.CreateDirectory(ProviderDir);
        File.WriteAllText(ConfigPath, "{\"endpoint\":\"wss://user\"}");

        var snapshot = Create().Read(_provider);

        Assert.AreEqual("wss://user", snapshot.Values["endpoint"], "用户值优先于默认值");
        Assert.AreEqual(30L, snapshot.Values["timeout"], "缺键回落默认值");
    }

    [TestMethod]
    public void 未知键原样保留()
    {
        Directory.CreateDirectory(ProviderDir);
        File.WriteAllText(ConfigPath, "{\"endpoint\":\"wss://user\",\"futureKey\":{\"nested\":7}}");

        var snapshot = Create().Read(_provider);

        Assert.IsTrue(snapshot.Values.ContainsKey("futureKey"), "未知键不得丢弃");
        var kept = (JsonElement)snapshot.Values["futureKey"]!;
        Assert.AreEqual(7, kept.GetProperty("nested").GetInt32());
    }

    [TestMethod]
    public void 类型不符回落默认值且不抛()
    {
        Directory.CreateDirectory(ProviderDir);
        // timeout 写成字符串、words 写成数字：都应按默认值处理。
        File.WriteAllText(ConfigPath, "{\"timeout\":\"三十\",\"words\":42}");

        var snapshot = Create().Read(_provider);

        Assert.AreEqual(30L, snapshot.Values["timeout"], "类型不符应回落 manifest 默认值");
        CollectionAssert.AreEqual(new[] { "a", "b" }, (string[])snapshot.Values["words"]!);
    }

    [TestMethod]
    public void 写入后为无BOM的UTF8且可原样再读()
    {
        var store = Create();
        var values = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["endpoint"] = "wss://write",
            ["timeout"] = 45L,
            ["enabled"] = false,
            ["mode"] = "snapshot",
            ["words"] = new[] { "x", "y", "z" },
        };

        Assert.IsTrue(store.TryWrite(_provider, values, out var error), error);

        var bytes = File.ReadAllBytes(ConfigPath);
        Assert.IsFalse(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "不得写 BOM");

        var text = Encoding.UTF8.GetString(bytes);
        Assert.IsFalse(text.Contains("\"endpoint\":null", StringComparison.Ordinal), "键应为小驼峰原文");

        var snapshot = store.Read(_provider);
        Assert.AreEqual("wss://write", snapshot.Values["endpoint"]);
        Assert.AreEqual(45L, snapshot.Values["timeout"]);
        Assert.AreEqual(false, snapshot.Values["enabled"]);
        Assert.AreEqual("snapshot", snapshot.Values["mode"]);
        CollectionAssert.AreEqual(new[] { "x", "y", "z" }, (string[])snapshot.Values["words"]!);
    }

    [TestMethod]
    public void 写入类型不符时返回失败且不落盘()
    {
        var store = Create();
        var values = new Dictionary<string, object?>(StringComparer.Ordinal) { ["timeout"] = "不是整数" };

        Assert.IsFalse(store.TryWrite(_provider, values, out var error));
        StringAssert.Contains(error, "timeout");
        Assert.IsFalse(File.Exists(ConfigPath), "写入失败不得留下半成品文件");
    }

    [TestMethod]
    public void 损坏配置备份为bad并重建()
    {
        Directory.CreateDirectory(ProviderDir);
        File.WriteAllText(ConfigPath, "{ 这不是 JSON");

        var snapshot = Create().Read(_provider);

        Assert.IsTrue(snapshot.WasReset);
        Assert.IsNotNull(snapshot.BackupPath);
        Assert.IsTrue(File.Exists(snapshot.BackupPath!), "损坏配置应备份为 config.bad.json");
        Assert.AreEqual("wss://a", snapshot.Values["endpoint"]);
    }

    [TestMethod]
    public void 配置路径落在用户数据目录下的providers目录()
    {
        var path = Create().GetConfigPath(_provider);

        Assert.AreEqual(
            Path.Combine(_directory, "providers", "stub", "config.json"),
            path);
    }
}
