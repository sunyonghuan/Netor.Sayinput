namespace Netor.Sayinput.Domain.Models;

/// <summary>启动自检要核对的一个模型资产。不触发下载。</summary>
public sealed record ModelAssetCheck(
    string Key,
    string Label,
    string Path,
    bool IsDirectory,
    long MinBytes,
    long? ExactBytes,
    string? Sha256);

/// <summary>磁盘上已经看到的事实。校验和仅在清单要求时才有值。</summary>
public readonly record struct ModelAssetFact(bool Exists, long Length, string? Sha256);
