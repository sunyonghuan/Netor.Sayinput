namespace Netor.Sayinput.Infrastructure.Platform.Update;

/// <summary>按路径、长度和最后写入时间记住校验和，避免每次启动都重算大文件。</summary>
public sealed record ModelHashCache
{
    public ModelHashCacheEntry[] Entries { get; init; } = [];
}

/// <summary>一条已算过的校验和。</summary>
public sealed record ModelHashCacheEntry
{
    public string Path { get; init; } = "";

    public long Length { get; init; }

    public long LastWriteUtcTicks { get; init; }

    public string Sha256 { get; init; } = "";
}
