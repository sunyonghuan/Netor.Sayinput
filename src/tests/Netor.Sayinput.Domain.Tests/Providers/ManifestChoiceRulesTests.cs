using System.Text.Json;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Tests.Providers;

/// <summary>
/// <c>fields[].choices</c> 与 <c>commands[].icon</c> 的声明校验（05 §5.5、§6.1、§8 规则 9/11）。
/// 这些声明写错时下拉永远拉不到东西、按钮画不出图标，都属于「构建期能拦住就不该留到运行期」。
/// </summary>
[TestClass]
public sealed class ManifestChoiceRulesTests
{
    private readonly ManifestValidator _validator = new();

    private static ProviderCommand ModelsCommand(int timeoutMs = 20000) => new()
    {
        Name = "models",
        Label = "拉取模型",
        TimeoutMs = timeoutMs,
    };

    private static ProviderField ModelField(
        ProviderFieldType type = ProviderFieldType.String,
        ProviderFieldChoices? choices = null,
        ProviderFieldConstraints? constraints = null) => new()
        {
            Key = "model",
            Label = "模型 ID",
            Type = type,
            Choices = choices ?? new ProviderFieldChoices { Command = "models" },
            Constraints = constraints,
        };

    [TestMethod]
    public void string字段引用已声明命令应通过()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b =>
            {
                b.Fields = [ModelField()];
                b.Commands = [ModelsCommand()];
            })));

        Assert.AreEqual(0, violations.Count, Describe(violations));
    }

    [TestMethod]
    public void choices引用未声明命令应失败()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b =>
            {
                b.Fields = [ModelField(choices: new ProviderFieldChoices { Command = "not-declared" })];
                b.Commands = [ModelsCommand()];
            })));

        AssertContains(violations, ManifestValidator.Rules.Commands, ManifestValidator.Messages.CommandInvalid);
    }

    [TestMethod]
    [DataRow(ProviderFieldType.Int)]
    [DataRow(ProviderFieldType.Bool)]
    [DataRow(ProviderFieldType.Text)]
    [DataRow(ProviderFieldType.List)]
    public void 非下拉类型声明choices应失败(ProviderFieldType type)
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b =>
            {
                b.Fields = [ModelField(type)];
                b.Commands = [ModelsCommand()];
            })));

        AssertContains(
            violations,
            ManifestValidator.Rules.FieldConstraints,
            ManifestValidator.Messages.FieldConstraintsInvalid);
    }

    [TestMethod]
    public void choices与options同时声明应失败()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b =>
            {
                b.Fields =
                [
                    ModelField(
                        ProviderFieldType.Enum,
                        constraints: new ProviderFieldConstraints
                        {
                            Options = [new ProviderEnumOption { Value = "a", Label = "A" }],
                        }),
                ];
                b.Commands = [ModelsCommand()];
            })));

        AssertContains(
            violations,
            ManifestValidator.Rules.FieldConstraints,
            ManifestValidator.Messages.FieldConstraintsInvalid);
    }

    [TestMethod]
    public void enum无固定options但用choices应通过()
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b =>
            {
                b.Fields = [ModelField(ProviderFieldType.Enum)];
                b.Commands = [ModelsCommand()];
            })));

        Assert.AreEqual(0, violations.Count, Describe(violations));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void choices命令名为空应失败(string command)
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b =>
            {
                b.Fields = [ModelField(choices: new ProviderFieldChoices { Command = command })];
                b.Commands = [ModelsCommand()];
            })));

        AssertContains(
            violations,
            ManifestValidator.Rules.FieldConstraints,
            ManifestValidator.Messages.FieldConstraintsInvalid);
    }

    [TestMethod]
    [DataRow(ProviderCommandIcons.Wifi)]
    [DataRow(ProviderCommandIcons.Refresh)]
    [DataRow(ProviderCommandIcons.Play)]
    [DataRow(ProviderCommandIcons.Download)]
    [DataRow(ProviderCommandIcons.Info)]
    [DataRow(ProviderCommandIcons.Trash)]
    public void 白名单内的图标应通过(string icon)
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Commands =
            [
                new ProviderCommand { Name = "ping", Label = "测试连接", TimeoutMs = 15000, Icon = icon },
            ])));

        Assert.AreEqual(0, violations.Count, Describe(violations));
    }

    [TestMethod]
    public void 未声明图标应通过()
    {
        var violations = _validator.Validate(ManifestFixture.Request(ManifestFixture.With()));

        Assert.AreEqual(0, violations.Count, Describe(violations));
    }

    [TestMethod]
    [DataRow("circle")]
    [DataRow("RefreshCw")]
    [DataRow("WIFI")]
    public void 白名单外的图标应失败(string icon)
    {
        var violations = _validator.Validate(ManifestFixture.Request(
            ManifestFixture.With(b => b.Commands =
            [
                new ProviderCommand { Name = "ping", Label = "测试连接", TimeoutMs = 15000, Icon = icon },
            ])));

        AssertContains(violations, ManifestValidator.Rules.Commands, ManifestValidator.Messages.CommandInvalid);
    }

    [TestMethod]
    public void 图标白名单与契约文档表格一致()
    {
        // 05 §6.1 的表格逐行列出的就是这六个；改表格必须同步改 ProviderCommandIcons。
        string[] documented = ["wifi", "refresh", "play", "download", "info", "trash"];

        CollectionAssert.AreEqual(
            documented,
            ProviderCommandIcons.Allowed.ToArray(),
            "ProviderCommandIcons.Allowed 与 05 §6.1 表格不一致");
    }

    private static void AssertContains(
        IReadOnlyList<ManifestViolation> violations,
        int rule,
        string message)
    {
        Assert.IsTrue(
            violations.Any(v => v.Rule == rule && v.Message == message),
            $"期望规则 {rule} 的「{message}」，实际：{Describe(violations)}");
    }

    private static string Describe(IReadOnlyList<ManifestViolation> violations) =>
        violations.Count == 0
            ? "(无违规)"
            : string.Join(" | ", violations.Select(v => v.ToString()));
}
