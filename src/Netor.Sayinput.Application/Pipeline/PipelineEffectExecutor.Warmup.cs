using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Pipeline;

public sealed partial class PipelineEffectExecutor
{
    /// <summary>
    /// 助理模式（assistant.enabled 且 inputMode=VoiceWake）下，唤醒由实时会话接管，不走听写；
    /// 启动预热听写供应商是多余的（会拉起子进程并记「听写供应商已就绪」）。
    /// 只跳过启动来源的预热：PTT 首按仍按既有路径现场预热（allowDictationFallback 场景）。
    /// </summary>
    private bool ShouldSkipDictationWarmup(PipelineEvent source)
    {
        return source is WarmupRequestedEvent
            && _options.Assistant.Enabled
            && _options.InputMode == InputMode.VoiceWake;
    }

    private void SkipDictationWarmup()
    {
        var token = _machine.WarmupToken ?? 0;
        _logger.LogInformation(
            "[Executor] Dictation warmup skipped: assistant mode owns voice wake (assistant.enabled=true, inputMode=VoiceWake); token={Token}",
            token);
        Post(new WarmupSkippedEvent(token));
    }
}
