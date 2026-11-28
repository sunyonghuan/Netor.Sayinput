namespace Netor.Sayinput.Domain.Models;

/// <summary>
/// 可选的模型完整性清单，放在安装目录 <c>models/integrity.json</c>。
/// 没有清单就不算 SHA256；有字节数或校验和时必须一致，失败只报告，不重新下载。
/// </summary>
public sealed record ModelIntegrityManifest
{
    public ModelIntegrityEntry[] Files { get; init; } = [];
}

/// <summary>清单中的一个文件。Bytes 为 0 表示不要求精确大小。</summary>
public sealed record ModelIntegrityEntry
{
    public string Path { get; init; } = "";

    public long Bytes { get; init; }

    public string Sha256 { get; init; } = "";
}
