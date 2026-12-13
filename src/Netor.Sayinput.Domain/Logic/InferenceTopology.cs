using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 推理拓扑判据：是否需要进程内推理宿主（<c>IInferenceHost</c> 与 <c>InProcessInferencePair</c>）。
/// 这是判断「是否需要进程内推理宿主」的唯一真源，Infrastructure 的注册门控与运行期卸载
/// 都必须调用本方法，不得在各处重复推导条件。
/// 注意：<c>Http + Local</c> 会返回 true，但 Http 注册分支自带整理实现且早返回，
/// 不得据此给 Http 注册进程内推理对。判据只回答「逻辑上需不需要本地推理」。
/// </summary>
public static class InferenceTopology
{
    /// <summary>
    /// 进程内 ASR、或语音供应商启用了本地回落、或整理走本地模型时，需要进程内推理宿主。
    /// </summary>
    /// <param name="asr">转写选项，读取 <see cref="AsrOptions.Engine"/> 与 <see cref="AsrOptions.AllowLocalFallback"/>。</param>
    /// <param name="polish">整理选项，读取 <see cref="PolishOptions.Engine"/>。</param>
    /// <returns>需要进程内推理宿主时为 <c>true</c>。</returns>
    public static bool NeedsInProcessHost(AsrOptions asr, PolishOptions polish) =>
        asr.Engine == AsrEngineKind.InProcess
        || (asr.Engine == AsrEngineKind.Provider && asr.AllowLocalFallback)
        || polish.Engine == PolishEngineKind.Local;
}
