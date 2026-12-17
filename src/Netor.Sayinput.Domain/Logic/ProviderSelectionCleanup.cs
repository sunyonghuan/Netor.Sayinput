using System.Linq;

using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 配置自愈：清掉当前开关下根本不会读取的供应商选择。
/// <para>
/// <c>asr.engine</c> 与 <c>provider.active.asr</c> 是两份互相独立的状态。选供应商时两处一起写，
/// 但用户后续把引擎改回 <see cref="AsrEngineKind.InProcess"/> 时只会动引擎，选择就留在配置里。
/// 这份残留不会被任何代码读到（<c>ProviderAsrEngine</c> 只在引擎为 Provider 时参与），
/// 却会让「读配置」的人误以为仍然走供应商，也会让设置页显示出与实际不符的选择。
/// </para>
/// <para>
/// <c>provider.active.realtime</c> 始终保留，不产生任何清理动作：用户明确配置过实时供应商与音色，
/// 程序不应因另一个开关的状态删除它。<c>assistant.enabled</c> 只决定本轮是否建助理会话，
/// 不决定是否删除配置（助理关闭时的诊断由 <c>ProviderSelectionSync.ApplyAll</c> 的日志承担）。
/// </para>
/// <para>
/// 清理是单向的、只删不猜：拿不到开关状态就保留原值，绝不替用户选一个供应商。
/// 每个槽位各自按启用条件判定；新增槽位时须在这里逐一补齐。
/// </para>
/// </summary>
public static class ProviderSelectionCleanup
{
    /// <param name="options">已加载的配置，不会被修改。</param>
    /// <param name="clearedProviderId">
    /// 被清掉的原选择，供调用方记日志；未清理时为空串。目前只有 asr 槽位会被清理。
    /// </param>
    public static AppOptions? Normalize(AppOptions options, out string clearedProviderId)
    {
        return Normalize(options, out clearedProviderId, out _, out _);
    }

    /// <summary>
    /// 同 <see cref="Normalize(AppOptions, out string)"/>，另外按槽位分别回报被清空的原值，供调用方如实记录
    /// 清理了哪个槽位；未清理的槽位回报为空串。清理规则与原重载完全相同。
    /// realtime 槽位不再被清理，<paramref name="clearedRealtimeId"/> 恒为空串，保留参数以维持调用契约。
    /// </summary>
    /// <param name="options">已加载的配置，不会被修改。</param>
    /// <param name="clearedProviderId">被清掉的原选择，含义同 <see cref="Normalize(AppOptions, out string)"/>。</param>
    /// <param name="clearedAsrId">被清空的 <c>provider.active.asr</c> 原值；该槽位未被清时为空串。</param>
    /// <param name="clearedRealtimeId">被清空的 <c>provider.active.realtime</c> 原值；恒为空串（该槽位始终保留）。</param>
    public static AppOptions? Normalize(
        AppOptions options,
        out string clearedProviderId,
        out string clearedAsrId,
        out string clearedRealtimeId)
    {
        ArgumentNullException.ThrowIfNull(options);
        clearedProviderId = string.Empty;
        clearedAsrId = string.Empty;
        clearedRealtimeId = string.Empty;

        var asrActive = string.Empty;

        // 引擎就是供应商：asr 选择此刻有实际作用，留着。
        if (options.Asr.Engine != AsrEngineKind.Provider)
        {
            asrActive = options.Provider.ActiveFor(ProviderSlot.Asr);
        }

        // realtime 选择始终保留：assistant.enabled 只决定本轮是否建会话，不决定是否删除配置。
        var realtimeActive = string.Empty;

        if (asrActive.Length == 0 && realtimeActive.Length == 0)
        {
            // 本来就没得清。
            return null;
        }

        clearedProviderId = string.Join(';', new[] { asrActive, realtimeActive }.Where(id => id.Length > 0));
        var provider = options.Provider;
        if (asrActive.Length > 0)
        {
            provider = provider.WithActive(ProviderSlot.Asr, string.Empty);
        }

        if (realtimeActive.Length > 0)
        {
            provider = provider.WithActive(ProviderSlot.Realtime, string.Empty);
        }

        clearedAsrId = asrActive;
        clearedRealtimeId = realtimeActive;
        return options with { Provider = provider };
    }
}