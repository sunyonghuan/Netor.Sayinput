using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.StateMachine;

/// <summary>转移结果要求编排层执行的动作。状态机不执行。</summary>
public abstract record PipelineEffect;

public sealed record StartAudioCaptureEffect : PipelineEffect;

public sealed record StopAudioCaptureEffect : PipelineEffect;

public sealed record OpenPttGateEffect(bool Open) : PipelineEffect;

public sealed record StartWarmupEffect(long? Token = null) : PipelineEffect;

public sealed record SubmitTranscriptionEffect(AudioSegment Segment) : PipelineEffect;

public sealed record RunPolishEffect(PolishMode Mode) : PipelineEffect;

/// <summary>
/// 回填意图。Enter、RequestId、Source 来自状态机保存的发送上下文；
/// 裸 PttReleased 不发明请求 ID，也不把 Enter 猜成 true。
/// </summary>
public sealed record RunInjectionEffect(bool Enter, string RequestId, SendSource Source) : PipelineEffect;

public sealed record SpeakEffect(string Text, CuePriority Priority) : PipelineEffect;

public sealed record BroadcastSnapshotEffect(AppStateSnapshot Snapshot) : PipelineEffect;

public sealed record StandbyAudioEffect : PipelineEffect;

public sealed record UnloadModelEffect : PipelineEffect;

public sealed record ClearBufferEffect : PipelineEffect;

public sealed record SaveAudioEffect : PipelineEffect;

public sealed record BeginShutdownEffect : PipelineEffect;

public sealed record WriteDumpEffect(Exception Error) : PipelineEffect;
