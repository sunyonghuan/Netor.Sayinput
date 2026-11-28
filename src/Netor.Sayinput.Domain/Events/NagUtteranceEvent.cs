namespace Netor.Sayinput.Domain.Events;

/// <summary>
/// 催办期间一句转写结束。回到催办监听，不把这句话送进听写缓冲。
/// </summary>
public sealed record NagUtteranceEvent : PipelineEvent;
