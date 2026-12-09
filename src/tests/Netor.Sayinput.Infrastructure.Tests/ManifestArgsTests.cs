using System.Text.Json;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Providers;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// manifest <c>commands[].args</c> 到领域模型的映射（09-配置与槽位契约 §4、§7.3、§9「args 映射」）。
/// 经公开的 <see cref="ManifestReader.Parse"/> 走真实的 JSON 模型与映射，不直接调用 internal 映射器。
/// </summary>
[TestClass]
public sealed class ManifestArgsTests
{
    private static readonly string SpeechsRoot = Path.Combine(RepoRoot(), "speechs");

    private static string RepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Netor.Sayinput.slnx")))
            {
                return current.Parent?.FullName ?? current.FullName;
            }

            if (File.Exists(Path.Combine(current.FullName, "src", "Netor.Sayinput.slnx")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return AppContext.BaseDirectory;
    }

    [TestMethod]
    [DataRow("qwen-realtime")]
    [DataRow("moss-live-realtime")]
    public void VoiceValidateArgs_ShouldMapToLiteralAndValuePlaceholder(string providerId)
    {
        var directory = Path.Combine(SpeechsRoot, providerId);
        Assert.IsTrue(File.Exists(Path.Combine(directory, ProviderManifest.FileName)), $"仓库内缺少 {providerId}/manifest.json");
        var json = File.ReadAllText(Path.Combine(directory, ProviderManifest.FileName));

        var descriptor = new ManifestReader(SpeechsRoot).Parse(json, directory).Descriptor;

        Assert.IsNotNull(descriptor);
        var command = descriptor.Commands.FirstOrDefault(c => string.Equals(c.Name, "voice-validate", StringComparison.Ordinal));
        Assert.IsNotNull(command, $"{providerId} 应声明 voice-validate 命令");
        CollectionAssert.AreEqual(new[] { "--voice-id", "{value}" }, command.Args.ToArray());
    }

    [TestMethod]
    public void NonStringArgItem_ShouldBeRejectedByValidator()
    {
        // args 含非字符串 JSON 项：映射后不得静默丢弃，必须由校验器按「命令声明无效」拦下（契约 §6.2）。
        const string json = """
            {
              "manifestVersion": 1,
              "id": "demo-provider",
              "name": "演示供应商",
              "version": "1.2.3",
              "slot": "asr",
              "runtimes": [ { "rid": "win-x64", "entry": "win-x64/provider.exe" } ],
              "capabilities": { "languages": [ "zh" ] },
              "fields": [],
              "commands": [ { "name": "test", "label": "测试连接", "timeoutMs": 10000, "args": [ "--voice-id", 42 ] } ]
            }
            """;
        var directory = Path.Combine(Path.GetTempPath(), "sayinput-manifest-args-tests", "demo-provider");

        var descriptor = new ManifestReader(Path.GetTempPath()).Parse(json, directory).Descriptor;

        Assert.IsNotNull(descriptor, "args 的类型问题应由校验器报告，而不是让解析失败");
        var request = new ManifestValidationRequest
        {
            DirectoryName = "demo-provider",
            DirectoryPath = directory,
            CurrentRid = "win-x64",
            ExistingIds = [],
            Descriptor = descriptor,
            SkipArtifactChecks = true,
        };

        var violations = new ManifestValidator().Validate(request);

        Assert.IsTrue(
            violations.Any(v => v.Rule == ManifestValidator.Rules.Commands && v.Message == ManifestValidator.Messages.CommandInvalid),
            "args 含非字符串项应报规则 11「命令声明无效」，实际：" + Describe(violations));
    }

    private static string Describe(IReadOnlyList<ManifestViolation> violations) =>
        violations.Count == 0 ? "(无违规)" : string.Join(" | ", violations.Select(v => v.ToString()));
}
