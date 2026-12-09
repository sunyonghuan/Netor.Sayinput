using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Application.Providers;

/// <summary>
/// 把 <c>provider.active.*</c> 的配置值搬进 <see cref="IProviderRegistry"/>（05 §7.3）。
/// 注册表只持有内存字典，配置变更本身不会通知它；启动、保存、重新加载都必须经过这里，
/// 否则 ProviderAsrEngine 读到的永远是「未选择可用的语音供应商」。
/// 当前同步 <see cref="ProviderSlot.Asr"/> 与 <see cref="ProviderSlot.Realtime"/> 两个槽位。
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

        // 两个槽位都在任何 return 之前同步：asr 为空时的提前返回不能跳过 realtime，
        // 否则助理会话会读到「未选择」。
        Apply(registry, options, ProviderSlot.Asr);
        Apply(registry, options, ProviderSlot.Realtime);

        var asr = options.Provider?.ActiveFor(ProviderSlot.Asr) ?? string.Empty;
        var engine = options.Asr.Engine;
        var realtime = options.Provider?.ActiveFor(ProviderSlot.Realtime) ?? string.Empty;
        var assistant = options.Assistant;

        // realtime 的提示日志同样不能被下面的 return 吞掉，故先于 asr 分支记录。
        if (assistant.Enabled && realtime.Length == 0)
        {
            // 助理已启用但没选实时供应商。下一个落点取决于 assistant.allowDictationFallback：
            // 允许时回落到听写链路（进程内推理），不允许时助理会话不可用会报错，两种结果的日志不能写成同一句。
            logger.LogInformation(
                assistant.AllowDictationFallback
                    ? "assistant.enabled=true 但 provider.active.realtime 为空，助理回落到听写链路（进程内推理）"
                    : "assistant.enabled=true 但 provider.active.realtime 为空，且已关闭听写回落，助理会话不可用会报错");
        }
        else if (!assistant.Enabled && realtime.Length > 0)
        {
            logger.LogInformation("已记录实时供应商选择 {Provider}，但 assistant.enabled=false，本轮不建助理会话", realtime);
        }

        if (engine == AsrEngineKind.Provider && asr.Length == 0)
        {
            // 引擎选了供应商但没选具体 id。下一个落点取决于 asr.allowLocalFallback：
            // 允许时回落到进程内推理，不允许时直接报错，两种结果的日志不能写成同一句。
            logger.LogInformation(
                options.Asr.AllowLocalFallback
                    ? "asr.engine=Provider 但 provider.active.asr 为空，转写回落到进程内推理"
                    : "asr.engine=Provider 但 provider.active.asr 为空，且已关闭本地回落，转写会报错");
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
