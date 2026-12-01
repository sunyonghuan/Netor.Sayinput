using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>provider 配置读写（07 §4.7、05 §7）。扁平 map，缺键取默认，未知键保留。</summary>
public interface IProviderConfigStore
{
    /// <summary>
    /// 读取指定 provider 的配置。文件不存在时以 manifest 默认值生成并落盘。
    /// 返回的字典包含全部 manifest 字段（缺键已填默认值），并额外保留未知键。
    /// </summary>
    ProviderConfigSnapshot Read(ProviderDescriptor provider);

    /// <summary>原子写入：临时文件 + 替换，禁止原地截断。</summary>
    /// <returns>写入成功返回 true 并给出绝对路径；失败返回 false 与原因。</returns>
    bool TryWrite(ProviderDescriptor provider, IReadOnlyDictionary<string, object?> values, out string? error);

    /// <summary>配置文件的绝对路径。</summary>
    string GetConfigPath(ProviderDescriptor provider);
}

/// <summary>一次读取的结果。<see cref="Values"/> 的键为 manifest 字段 key 或未知键原文。</summary>
public sealed record ProviderConfigSnapshot
{
    /// <summary>字段 key / 未知键 → 值（已按 manifest 类型归一为 string / long / bool / string[]）。</summary>
    public required IReadOnlyDictionary<string, object?> Values { get; init; }

    /// <summary>文件是否原本存在；false 时表示本次用的是刚生成并落盘的默认值。</summary>
    public bool Existed { get; init; }

    /// <summary>文件损坏并已备份重建时为 true，界面应提示「配置已重置」。</summary>
    public bool WasReset { get; init; }

    /// <summary>损坏备份的路径；未发生重置时为 null。</summary>
    public string? BackupPath { get; init; }
}
