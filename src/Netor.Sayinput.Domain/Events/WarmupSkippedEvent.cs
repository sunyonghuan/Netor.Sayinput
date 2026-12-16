using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

/// <summary>
/// 听写预热被跳过（助理模式启动）。与 <see cref="WarmupCompletedEvent"/> 的区别：
/// 不把 <c>IsModelLoaded</c> 置为 true，也不触发「模型加载完成」播报；
/// 状态机只回到 Sleeping，后续 PTT 首次按下仍走正常预热。
/// </summary>
public sealed record WarmupSkippedEvent(long Token) : PipelineEvent;
