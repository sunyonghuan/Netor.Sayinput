using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Application.Providers;

/// <summary>
/// 把 <c>provider.active.*</c> 的配置值搬进 <see cref="IProviderRegistry"/>（05 §7.3）。
/// 注册表只持有内存字典，配置变更本身不会通知它；启动、保存、重新加载都必须经过这里，
/// 否则 ProviderAsrEngine 读到的永远是「未选择可用的语音供应商」。
/// </summary>
public static class ProviderSelectionSync
{
    /// <summary>把指定槽位的配置值写入注册表；空串等价于清空选择。</summary>
    public static void Apply(IProviderRegistry registry, AppOptions options, ProviderSlot slot)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(options);

        registry.SetActive(slot, options.Provider?.ActiveFor(slot));
    }

    /// <summary>把本轮要用的全部槽位对齐一次，并说明是否改动了注册表。</summary>
    public static void ApplyAll(IProviderRegistry registry, AppOptions options, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        Apply(registry, options, ProviderSlot.Asr);

        var asr = options.Provider?.ActiveFor(ProviderSlot.Asr) ?? string.Empty;
        var engine = options.Asr.Engine;

        if (engine == AsrEngineKind.Provider && asr.Length == 0)
        {
            // 引擎选了供应商但没选具体 id：这不是错误配置，只是回落到进程内推理，记一次便于排查。
            logger.LogInformation("asr.engine=Provider 但 provider.active.asr 为空，转写回落到进程内推理");
            return;
        }

        if (engine != AsrEngineKind.Provider && asr.Length > 0)
        {
            logger.LogInformation(
                "已记录供应商选择 {Provider}，但 asr.engine={Engine}，本轮转写不走供应商",
                asr,
                engine);
        }
    }
}
