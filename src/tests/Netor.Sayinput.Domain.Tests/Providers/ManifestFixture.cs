using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Tests.Providers;

/// <summary>构造 manifest 校验测试样本。各测试只改动关心的一两个字段，其余保持合法。</summary>
internal static class ManifestFixture
{
    public const string ValidId = "demo-provider";
    public const string ValidDirectoryName = ValidId;

    /// <summary>当前测试机 RID：固定 win-x64，避免依赖实际运行平台。</summary>
    public const string TestRid = "win-x64";

    /// <summary>构造校验请求；默认跳过产物检查（测试目录里没有真实可执行文件）。</summary>
    public static ManifestValidationRequest Request(
        ProviderDescriptor descriptor,
        string? directoryName = null,
        string? currentRid = TestRid,
        IReadOnlyCollection<string>? existingIds = null,
        bool skipArtifacts = true) => new()
        {
            DirectoryName = directoryName ?? ValidDirectoryName,
            DirectoryPath = Path.Combine(Path.GetTempPath(), "sayinput-provider-tests", ValidDirectoryName),
            CurrentRid = currentRid,
            ExistingIds = existingIds ?? [],
            Descriptor = descriptor,
            SkipArtifactChecks = skipArtifacts,
        };

    /// <summary>以默认合法描述符为基础改一两个字段。</summary>
    public static ProviderDescriptor With(Action<DescriptorBuilder>? mutate = null)
    {
        var builder = new DescriptorBuilder();
        mutate?.Invoke(builder);
        return builder.Build();
    }

    /// <summary>可变描述符构造器。默认值等于一个全部规则通过的 manifest。</summary>
    internal sealed class DescriptorBuilder
    {
        public string Id { get; set; } = ValidId;

        public string Name { get; set; } = "演示供应商";

        public string? Description { get; set; } = "用于契约一致性测试";

        public string Version { get; set; } = "1.2.3";

        public int ManifestVersion { get; set; } = ProviderManifest.SupportedVersion;

        public ProviderSlot Slot { get; set; } = ProviderSlot.Asr;

        public IReadOnlyList<ProviderRuntimeEntry> Runtimes { get; set; } =
        [
            new ProviderRuntimeEntry { Rid = "win-x64", Entry = "win-x64/provider.exe" },
            new ProviderRuntimeEntry { Rid = "linux-x64", Entry = "linux-x64/provider" },
        ];

        public ProviderCapabilities Capabilities { get; set; } = new();

        public IReadOnlyList<ProviderField> Fields { get; set; } =
        [
            new ProviderField
            {
                Key = "endpoint",
                Label = "服务地址",
                Type = ProviderFieldType.String,
                Required = true,
                Constraints = new ProviderFieldConstraints { MaxLength = 512 },
            },
        ];

        public IReadOnlyList<ProviderCommand> Commands { get; set; } =
        [
            new ProviderCommand
            {
                Name = "test",
                Label = "测试连接",
                TimeoutMs = 10000,
            },
        ];

        public ProviderDescriptor Build() => new()
        {
            Id = Id,
            Name = Name,
            Description = Description,
            Version = Version,
            ManifestVersion = ManifestVersion,
            Slot = Slot,
            DirectoryPath = Path.Combine(Path.GetTempPath(), "sayinput-provider-tests", ValidDirectoryName),
            Runtimes = Runtimes,
            Capabilities = Capabilities,
            Fields = Fields,
            Commands = Commands,
        };
    }
}
