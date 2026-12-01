using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Models;

/// <summary>
/// 语音供应商选择（07 §2.2 的 <c>provider</c> 对象、05 §7.3）。
/// 键为槽位字面量，值为 <c>speechs/&lt;id&gt;</c> 的 id；空串表示回落到进程内推理。
/// </summary>
public sealed record ProviderOptions
{
    /// <summary><c>provider.active.asr</c> 的槽位键。</summary>
    public const string AsrSlotKey = ProviderSlotNames.Asr;

    /// <summary>槽位字面量 → provider id。默认只登记 asr，且为空串（不选）。</summary>
    public IReadOnlyDictionary<string, string> Active { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal) { [AsrSlotKey] = string.Empty };

    /// <summary>读取指定槽位的选择；缺键或空串返回空串（调用方回落进程内推理）。</summary>
    public string ActiveFor(ProviderSlot slot)
    {
        var key = ProviderSlotNames.ToName(slot);
        if (key.Length == 0 || Active is null)
        {
            return string.Empty;
        }

        return Active.TryGetValue(key, out var id) ? id ?? string.Empty : string.Empty;
    }

    /// <summary>写入指定槽位的选择，保留其他槽位原值；空串等价于清空选择。</summary>
    public ProviderOptions WithActive(ProviderSlot slot, string? providerId)
    {
        var key = ProviderSlotNames.ToName(slot);
        if (key.Length == 0)
        {
            return this;
        }

        var next = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Active is not null)
        {
            foreach (var (existingKey, existingValue) in Active)
            {
                next[existingKey] = existingValue ?? string.Empty;
            }
        }

        next[key] = providerId ?? string.Empty;
        return this with { Active = next };
    }
}
