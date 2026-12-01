using System.Text.Json;

namespace Netor.Sayinput.Domain.Providers;

/// <summary>
/// 已校验的供应商视图（05 §3–§6）。只在通过 <c>ManifestValidator</c> 全部规则后构造。
/// 未知键通过 <see cref="ExtensionData"/> 保留，往返不丢（05 §7.1）。
/// </summary>
public sealed record ProviderDescriptor
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string? Description { get; init; }

    public required string Version { get; init; }

    /// <summary>manifest 结构版本。主程序支持的最高值见 <see cref="ProviderManifest.SupportedVersion"/>。</summary>
    public int ManifestVersion { get; init; } = ProviderManifest.SupportedVersion;

    public ProviderSlot Slot { get; init; } = ProviderSlot.Unknown;

    /// <summary>manifest 所在目录的绝对路径，用于诊断与 CLI 启动。</summary>
    public required string DirectoryPath { get; init; }

    public required IReadOnlyList<ProviderRuntimeEntry> Runtimes { get; init; }

    public required ProviderCapabilities Capabilities { get; init; }

    public required IReadOnlyList<ProviderField> Fields { get; init; }

    public IReadOnlyList<ProviderCommand> Commands { get; init; } = [];

    /// <summary>本条 manifest 的未知顶层键，原样保留。</summary>
    public IReadOnlyDictionary<string, JsonElement> ExtensionData { get; init; } =
        new Dictionary<string, JsonElement>();

    /// <summary>取当前 RID 的入口绝对路径；不存在返回 null。</summary>
    public string? ResolveEntryPath(string rid)
    {
        var entry = Runtimes.FirstOrDefault(r => string.Equals(r.Rid, rid, StringComparison.Ordinal));
        return entry is null ? null : Path.Combine(DirectoryPath, entry.Entry.Replace('/', Path.DirectorySeparatorChar));
    }
}

/// <summary><c>runtimes[]</c>（05 §3.2）。</summary>
public sealed record ProviderRuntimeEntry
{
    public required string Rid { get; init; }

    /// <summary>相对 <c>speechs/&lt;id&gt;/</c> 的路径，首段必须等于 <see cref="Rid"/>。</summary>
    public required string Entry { get; init; }
}

/// <summary><c>capabilities</c>（05 §4）。</summary>
public sealed record ProviderCapabilities
{
    public PartialMode Partial { get; init; } = PartialMode.None;

    /// <summary>是否支持边录边出文本；false 时主进程只在 Final 更新面板。</summary>
    public bool Streaming { get; init; } = true;

    /// <summary>供应商期望的音频参数，仅供展示与兼容提示，不改变主进程行为（02 §9 D7）。</summary>
    public ProviderAudioFormat Audio { get; init; } = new();

    /// <summary>BCP-47 语言候选，设置页据此生成语言下拉。</summary>
    public IReadOnlyList<string> Languages { get; init; } = [ProviderAudioFormat.DefaultLanguage];
}

/// <summary><c>capabilities.audio</c>：供应商侧期望值，主程序恒定上送 16 kHz / mono / s16le / 40 ms。</summary>
public sealed record ProviderAudioFormat
{
    public const int DefaultSampleRate = 16000;
    public const int DefaultChannels = 1;
    public const int DefaultChunkMs = 40;
    public const string DefaultLanguage = "zh";

    public int SampleRate { get; init; } = DefaultSampleRate;

    public int Channels { get; init; } = DefaultChannels;

    public int ChunkMs { get; init; } = DefaultChunkMs;

    /// <summary>是否与主程序固定上送格式完全一致；不一致时设置页显示「子进程会内部转换」。</summary>
    public bool MatchesMainProcess =>
        SampleRate == DefaultSampleRate && Channels == DefaultChannels && ChunkMs == DefaultChunkMs;
}

/// <summary><c>fields[]</c>（05 §5）。</summary>
public sealed record ProviderField
{
    public required string Key { get; init; }

    public required string Label { get; init; }

    public ProviderFieldType Type { get; init; } = ProviderFieldType.Unknown;

    /// <summary>分组标题；缺省归入「通用」。</summary>
    public string? Group { get; init; }

    /// <summary>组内排序，缺省按声明顺序。</summary>
    public int? Order { get; init; }

    public bool Required { get; init; }

    /// <summary>默认值原文。类型是否匹配由校验规则 10 判定，解析层不转换、不抛。</summary>
    public JsonElement? Default { get; init; }

    public string? Placeholder { get; init; }

    public string? Help { get; init; }

    /// <summary>true 时收进「高级」折叠区。</summary>
    public bool Advanced { get; init; }

    public ProviderFieldConstraints? Constraints { get; init; }

    /// <summary>候选值由命令实时提供（05 §5.5）；非 null 时界面渲染为下拉 + 拉取按钮。</summary>
    public ProviderFieldChoices? Choices { get; init; }
}

/// <summary>
/// <c>fields[].choices</c>（05 §5.5）：候选值不写死在 manifest 里，而是由某个命令在运行时取回。
/// 主程序只负责「跑命令、把 <c>data.choices</c> 灌进下拉」，不认识任何具体供应商。
/// </summary>
public sealed record ProviderFieldChoices
{
    /// <summary>提供候选值的命令名，必须同时出现在 <c>commands[]</c> 中。</summary>
    public required string Command { get; init; }

    /// <summary>拉取按钮的悬停说明；缺省时界面用内置文案。</summary>
    public string? Label { get; init; }
}

/// <summary><c>fields[].constraints</c>（05 §5.3）。</summary>
public sealed record ProviderFieldConstraints
{
    public string? Pattern { get; init; }

    public int? MinLength { get; init; }

    public int? MaxLength { get; init; }

    public long? Min { get; init; }

    public long? Max { get; init; }

    /// <summary><c>enum</c> 必须有非空选项，且 <c>value</c> 唯一。</summary>
    public IReadOnlyList<ProviderEnumOption>? Options { get; init; }

    public string? ItemPattern { get; init; }
}

/// <summary><c>constraints.options[]</c>。</summary>
public sealed record ProviderEnumOption
{
    public required string Value { get; init; }

    public required string Label { get; init; }
}

/// <summary><c>commands[]</c>（05 §6）。</summary>
public sealed record ProviderCommand
{
    public required string Name { get; init; }

    public required string Label { get; init; }

    public string? Description { get; init; }

    /// <summary>
    /// 按钮图标名（05 §6.1）。界面渲染为图标按钮 + 悬停提示，取值为
    /// <see cref="ProviderCommandIcons"/> 的允许集合；缺省或未知时界面回退到文字按钮。
    /// </summary>
    public string? Icon { get; init; }

    public required int TimeoutMs { get; init; }

    /// <summary><c>none</c> 或 <c>stderr</c>。</summary>
    public string Progress { get; init; } = ProviderCommandProgress.None;

    public bool ShowOutput { get; init; } = true;

    /// <summary>命令入参声明，不渲染到设置页表单，只在执行前弹窗收集。</summary>
    public IReadOnlyList<ProviderCommandArg> Args { get; init; } = [];

    public bool ProgressViaStderr => string.Equals(Progress, ProviderCommandProgress.Stderr, StringComparison.Ordinal);
}

/// <summary><c>commands[].progress</c> 取值。</summary>
public static class ProviderCommandProgress
{
    public const string None = "none";
    public const string Stderr = "stderr";
}

/// <summary><c>commands[].args[]</c>：字段属性同 <c>fields[]</c>，但不进设置页。</summary>
public sealed record ProviderCommandArg
{
    public required string Key { get; init; }

    public required string Label { get; init; }

    public ProviderFieldType Type { get; init; } = ProviderFieldType.Unknown;

    public bool Required { get; init; }

    public JsonElement? Default { get; init; }

    public ProviderFieldConstraints? Constraints { get; init; }
}

/// <summary>provider 的可用性判定结果（05 §8）。任何失败都进列表并带原因，不静默丢弃。</summary>
public sealed record ProviderAvailability
{
    private ProviderAvailability(bool available, string? reason)
    {
        IsAvailable = available;
        Reason = reason;
    }

    public bool IsAvailable { get; }

    /// <summary>不可用时面向用户的原因文案；可用时为 null。</summary>
    public string? Reason { get; }

    public static ProviderAvailability Available { get; } = new(true, null);

    public static ProviderAvailability Unavailable(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new ProviderAvailability(false, reason);
    }
}

/// <summary>注册表中的一项：描述符 + 可用性。不可用项同样出现在结果里。</summary>
public sealed record RegisteredProvider
{
    public required ProviderDescriptor Descriptor { get; init; }

    public required ProviderAvailability Availability { get; init; }
}
