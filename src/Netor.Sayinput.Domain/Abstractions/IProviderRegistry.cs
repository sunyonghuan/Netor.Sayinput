using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>供应商注册表：扫描 <c>speechs/*/manifest.json</c> 并给出可用性（02 M17、05 §8）。</summary>
public interface IProviderRegistry
{
    /// <summary>
    /// 重新扫描。不可用项同样返回，附原因，不静默丢弃。
    /// </summary>
    IReadOnlyList<RegisteredProvider> Scan();

    /// <summary>取最近一次扫描结果；未扫描过时先扫描一次。</summary>
    IReadOnlyList<RegisteredProvider> Providers { get; }

    /// <summary>按槽位取当前选中的可用供应商；未选或不可用返回 null（调用方回落进程内推理）。</summary>
    ProviderDescriptor? Active(ProviderSlot slot);

    /// <summary>设置活动供应商 id；空串表示回落到进程内推理。</summary>
    void SetActive(ProviderSlot slot, string? providerId);
}
