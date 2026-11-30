namespace Netor.Sayinput.Domain.Models;

/// <summary>启动时探测到的图形处理器信息。</summary>
public sealed record GpuDeviceInfo(
    string Id,
    string Name,
    long DedicatedMemoryBytes,
    ComputeBackend Backend)
{
    public string DisplayName => DedicatedMemoryBytes > 0
        ? $"{Name}（{DedicatedMemoryBytes / (1024d * 1024 * 1024):0.0} GiB 显存）"
        : string.IsNullOrEmpty(Id) ? Name : $"{Name}（显存未知）";
}
