using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 配置自愈：清掉引擎根本不会读取的供应商选择。
/// <para>
/// <c>asr.engine</c> 与 <c>provider.active.asr</c> 是两份互相独立的状态。选供应商时两处一起写，
/// 但用户后续把引擎改回 <see cref="AsrEngineKind.InProcess"/> 时只会动引擎，选择就留在配置里。
/// 这份残留不会被任何代码读到（<c>ProviderAsrEngine</c> 只在引擎为 Provider 时参与），
/// 却会让「读配置」的人误以为仍然走供应商，也会让设置页显示出与实际不符的选择。
/// </para>
/// <para>
/// 清理是单向的、只删不猜：拿不到引擎就保留原值，绝不替用户选一个供应商。
/// 首版只有 <see cref="ProviderSlot.Asr"/> 一个槽位，故按 asr 判定；
/// 新增槽位时须在这里逐一补齐各自的启用条件。
/// </para>
/// </summary>
public static class ProviderSelectionCleanup
{
    /// <summary>
    /// 返回清理后的配置；无残留可清时返回 <see langword="null"/>（调用方据此跳过回写）。
    /// </summary>
    /// <param name="options">已加载的配置，不会被修改。</param>
    /// <param name="clearedProviderId">被清掉的原选择，供调用方记日志；未清理时为空串。</param>
    public static AppOptions? Normalize(AppOptions options, out string clearedProviderId)
    {
        ArgumentNullException.ThrowIfNull(options);
        clearedProviderId = string.Empty;

        // 引擎就是供应商：选择此刻有实际作用，留着。
        if (options.Asr.Engine == AsrEngineKind.Provider)
        {
            return null;
        }

        var active = options.Provider.ActiveFor(ProviderSlot.Asr);
        if (active.Length == 0)
        {
            // 本来就没选，没什么可清。
            return null;
        }

        clearedProviderId = active;
        return options with { Provider = options.Provider.WithActive(ProviderSlot.Asr, string.Empty) };
    }
}
