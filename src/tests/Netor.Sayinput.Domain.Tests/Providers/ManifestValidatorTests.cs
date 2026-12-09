using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Tests.Providers;

/// <summary>
/// manifest 校验规则 1–15 的逐条用例（05 §8、02 §13 C-12 / TC-PRV-01·02）。
/// 每条规则至少一个失败样本，并断言返回的规则号与文案。
/// </summary>
[TestClass]
public sealed class ManifestValidatorTests
{
    private readonly ManifestValidator _validator = new();

    [TestMethod]
    public void 合法manifest应零违规()
    {
        var violations = _validator.Validate(ManifestFixture.Request(ManifestFixture.With()));

        Assert.AreEqual(0, violations.Count, Describe(violations));
    }

    [TestMethod]
    public void 规则1_解析失败只报一条格式错误()
    {
        var request = new ManifestValidationRequest
        {
            DirectoryName = ManifestFixture.ValidDirectoryName,
            DirectoryPath = Path.GetTempPath(),
            CurrentRid = ManifestFixture.TestRid,
            Descriptor = null,
            ReadError = "尾随逗号",
        };

        var violations = _validator.Validate(request);

        Assert.AreEqual(1, violations.Count);
        Assert.AreEqual(ManifestValidator.Rules.Json, violations[0].Rule);
        Assert.AreEqual(ManifestValidator.Messages.InvalidJson, violations[0].Message);
    }

    [TestMethod]
    public void 规则2_manifestVersion超上限()
    {
        var descriptor = ManifestFixture.With(b => b.ManifestVersion = ProviderManifest.SupportedVersion + 1);

        var violations = _validator.Validate(ManifestFixture.Request(descriptor));

        AssertContains(violations, ManifestValidator.Rules.Version, ManifestValidator.Messages.UnsupportedVersion);
    }

    [TestMethod]
    public void 规则3_id与目录名不一致()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(),
            directoryName: "other-provider"));

        AssertContains(violations, ManifestValidator.Rules.Id, ManifestValidator.Messages.IdMismatch);
    }

    [TestMethod]
    [DataRow("Demo-Provider")]
    [DataRow("demo_provider")]
    [DataRow("a")]
    [DataRow("-demo")]
    public void 规则3_id不符合命名规则(string id)
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Id = id),
            directoryName: id));

        AssertContains(violations, ManifestValidator.Rules.Id, ManifestValidator.Messages.IdMismatch);
    }

    [TestMethod]
    public void 规则4_id全局重复()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(),
            existingIds: [ManifestFixture.ValidId, "another"]));

        AssertContains(violations, ManifestValidator.Rules.IdUnique, ManifestValidator.Messages.IdDuplicated);
    }

    [TestMethod]
    public void 规则5_runtimes为空()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Runtimes = [])));

        AssertContains(violations, ManifestValidator.Rules.Runtimes, ManifestValidator.Messages.RuntimesInvalid);
    }

    [TestMethod]
    public void 规则5_rid不在允许集合()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Runtimes =
            [
                new ProviderRuntimeEntry { Rid = "win-arm64", Entry = "win-arm64/provider.exe" },
            ]),
            currentRid: "win-x64"));

        AssertContains(violations, ManifestValidator.Rules.Runtimes, ManifestValidator.Messages.RuntimesInvalid);
    }

    [TestMethod]
    public void 规则6_entry首段不等于rid()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Runtimes =
            [
                new ProviderRuntimeEntry { Rid = "win-x64", Entry = "linux-x64/provider.exe" },
            ])));

        AssertContains(violations, ManifestValidator.Rules.Entry, ManifestValidator.Messages.EntryOutOfRange);
    }

    [TestMethod]
    [DataRow("win-x64/../../evil.exe")]
    [DataRow("/abs/provider.exe")]
    [DataRow("win-x64/sub/provider.exe")]
    [DataRow("win-x64")]
    public void 规则6_entry越界或形态不符(string entry)
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Runtimes =
            [
                new ProviderRuntimeEntry { Rid = "win-x64", Entry = entry },
            ])));

        AssertContains(violations, ManifestValidator.Rules.Entry, ManifestValidator.Messages.EntryOutOfRange);
    }

    [TestMethod]
    public void 规则8_capabilities_languages为空()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Capabilities = new ProviderCapabilities { Languages = [] })));

        AssertContains(
            violations,
            ManifestValidator.Rules.Capabilities,
            ManifestValidator.Messages.CapabilitiesIncomplete);
    }

    [TestMethod]
    public void 规则8_audio_sampleRate非正()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Capabilities = new ProviderCapabilities
            {
                Audio = new ProviderAudioFormat { SampleRate = 0 },
            })));

        AssertContains(
            violations,
            ManifestValidator.Rules.Capabilities,
            ManifestValidator.Messages.CapabilitiesIncomplete);
    }

    [TestMethod]
    public void 规则9_字段key重复()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Fields =
            [
                new ProviderField { Key = "endpoint", Label = "地址", Type = ProviderFieldType.String },
                new ProviderField { Key = "endpoint", Label = "地址2", Type = ProviderFieldType.String },
            ])));

        AssertContains(violations, ManifestValidator.Rules.Fields, ManifestValidator.Messages.FieldInvalid);
    }

    [TestMethod]
    public void 规则9_字段key格式非法()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Fields =
            [
                new ProviderField { Key = "1abc", Label = "地址", Type = ProviderFieldType.String },
            ])));

        AssertContains(violations, ManifestValidator.Rules.Fields, ManifestValidator.Messages.FieldInvalid);
    }

    [TestMethod]
    public void 规则9_未知字段类型()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Fields =
            [
                new ProviderField { Key = "endpoint", Label = "地址", Type = ProviderFieldType.Unknown },
            ])));

        AssertContains(violations, ManifestValidator.Rules.Fields, ManifestValidator.Messages.FieldInvalid);
    }

    [TestMethod]
    public void 规则10_enum缺options()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Fields =
            [
                new ProviderField { Key = "mode", Label = "模式", Type = ProviderFieldType.Enum },
            ])));

        AssertContains(
            violations,
            ManifestValidator.Rules.FieldConstraints,
            ManifestValidator.Messages.FieldConstraintsInvalid);
    }

    [TestMethod]
    public void 规则10_options取值重复()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Fields =
            [
                new ProviderField
                {
                    Key = "mode",
                    Label = "模式",
                    Type = ProviderFieldType.Enum,
                    Constraints = new ProviderFieldConstraints
                    {
                        Options =
                        [
                            new ProviderEnumOption { Value = "a", Label = "A" },
                            new ProviderEnumOption { Value = "a", Label = "A2" },
                        ],
                    },
                },
            ])));

        AssertContains(
            violations,
            ManifestValidator.Rules.FieldConstraints,
            ManifestValidator.Messages.FieldConstraintsInvalid);
    }

    [TestMethod]
    public void 规则10_约束与类型不匹配()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Fields =
            [
                new ProviderField
                {
                    Key = "endpoint",
                    Label = "地址",
                    Type = ProviderFieldType.String,
                    Constraints = new ProviderFieldConstraints { Min = 1, Max = 10 },
                },
            ])));

        AssertContains(
            violations,
            ManifestValidator.Rules.FieldConstraints,
            ManifestValidator.Messages.FieldConstraintsInvalid);
    }

    [TestMethod]
    public void 规则10_default与type不匹配()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Fields =
            [
                new ProviderField
                {
                    Key = "retries",
                    Label = "重试次数",
                    Type = ProviderFieldType.Int,
                    Default = System.Text.Json.JsonDocument
                        .Parse("\"three\"")
                        .RootElement.Clone(),
                },
            ])));

        AssertContains(
            violations,
            ManifestValidator.Rules.FieldConstraints,
            ManifestValidator.Messages.FieldConstraintsInvalid);
    }

    [TestMethod]
    public void 规则11_命令名占用serve()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Commands =
            [
                new ProviderCommand { Name = "serve", Label = "常驻", TimeoutMs = 5000 },
            ])));

        AssertContains(violations, ManifestValidator.Rules.Commands, ManifestValidator.Messages.CommandInvalid);
    }

    [TestMethod]
    public void 规则11_命令超时越界()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Commands =
            [
                new ProviderCommand { Name = "test", Label = "测试", TimeoutMs = 500 },
            ])));

        AssertContains(violations, ManifestValidator.Rules.Commands, ManifestValidator.Messages.CommandInvalid);
    }

    [TestMethod]
    public void 规则11_命令名重复()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Commands =
            [
                new ProviderCommand { Name = "test", Label = "测试", TimeoutMs = 5000 },
                new ProviderCommand { Name = "test", Label = "测试2", TimeoutMs = 5000 },
            ])));

        AssertContains(violations, ManifestValidator.Rules.Commands, ManifestValidator.Messages.CommandInvalid);
    }

    [TestMethod]
    public void 规则11_progress取值非法()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Commands =
            [
                new ProviderCommand { Name = "test", Label = "测试", TimeoutMs = 5000, Progress = "file" },
            ])));

        AssertContains(violations, ManifestValidator.Rules.Commands, ManifestValidator.Messages.CommandInvalid);
    }

    /// <summary>规则 11 的 args 子规则（09-配置与槽位契约 §4.3、§7.3）。</summary>
    [TestMethod]
    public void 规则11_args的value占位符出现两次()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Commands =
            [
                new ProviderCommand
                {
                    Name = "voice-validate",
                    Label = "校验音色",
                    TimeoutMs = 10000,
                    Args = ["{value}", "{value}"],
                },
            ])));

        AssertContains(violations, ManifestValidator.Rules.Commands, ManifestValidator.Messages.CommandInvalid);
    }

    [TestMethod]
    [DataRow(" ")]
    [DataRow("")]
    [DataRow("\t")]
    public void 规则11_args含空白项(string blank)
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Commands =
            [
                new ProviderCommand
                {
                    Name = "voice-validate",
                    Label = "校验音色",
                    TimeoutMs = 10000,
                    Args = ["--voice-id", blank, "{value}"],
                },
            ])));

        AssertContains(violations, ManifestValidator.Rules.Commands, ManifestValidator.Messages.CommandInvalid);
    }

    [TestMethod]
    public void 规则11_args合法的value占位符应通过()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Commands =
            [
                new ProviderCommand
                {
                    Name = "voice-validate",
                    Label = "校验音色",
                    TimeoutMs = 10000,
                    Args = ["--voice-id", "{value}"],
                },
            ])));

        Assert.AreEqual(0, violations.Count, Describe(violations));
    }

    [TestMethod]
    public void 规则12_当前Rid不在runtimes中()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(),
            currentRid: "osx-arm64"));

        AssertContains(
            violations,
            ManifestValidator.Rules.CurrentRuntime,
            ManifestValidator.Messages.UnsupportedRuntime);
    }

    [TestMethod]
    public void 规则12_无法判定当前Rid()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(),
            currentRid: null));

        AssertContains(
            violations,
            ManifestValidator.Rules.CurrentRuntime,
            ManifestValidator.Messages.UnsupportedRuntime);
    }

    /// <summary>规则 13 / 14 需要真实文件，单独在 ManifestArtifactTests 覆盖。</summary>

    private static void AssertContains(
        IReadOnlyList<ManifestViolation> violations,
        int rule,
        string message,
        string? because = null)
    {
        Assert.IsTrue(
            violations.Any(v => v.Rule == rule && v.Message == message),
            $"期望规则 {rule} 的「{message}」，实际：{Describe(violations)}{because}");
    }


    private static string Describe(IReadOnlyList<ManifestViolation> violations) =>
        violations.Count == 0
            ? "(无违规)"
            : string.Join(" | ", violations.Select(v => v.ToString()));
}
