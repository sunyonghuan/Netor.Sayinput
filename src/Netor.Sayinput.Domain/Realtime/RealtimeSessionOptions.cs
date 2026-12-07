namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 实时语音会话的打开参数：由 Application 层组装后交给 Provider 建立会话。
/// </summary>
/// <param name="ProviderId">语音供应商标识，用于选择 speechs/ 下的适配子进程。</param>
/// <param name="Model">会话使用的模型标识，由 Provider 解释。</param>
/// <param name="VoiceId">输出语音的音色标识，由 Provider 解释。</param>
/// <param name="Tools">会话可用的工具描述列表，无工具时传空列表。</param>
/// <param name="HangUpTimeout">挂断超时：无活动达到该时长后由上层结束会话。</param>
public sealed record RealtimeSessionOptions(
    string ProviderId,
    string Model,
    string VoiceId,
    IReadOnlyList<RealtimeToolDescriptor> Tools,
    TimeSpan HangUpTimeout)
{
    /// <summary>是否允许模型输出语音；默认开启，关闭后仅回文本。</summary>
    public bool OutputEnabled { get; init; } = true;

    /// <summary>上行音频采样率（Hz），默认 16000。</summary>
    public int InputSampleRate { get; init; } = 16000;

    /// <summary>下行音频采样率（Hz），默认 24000。</summary>
    public int OutputSampleRate { get; init; } = 24000;
}