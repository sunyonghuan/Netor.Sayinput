using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Application.Injection;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Pipeline;

public sealed partial class PipelineEffectExecutor
{
    private async Task PolishAsync(PolishMode mode, CancellationToken ct)
    {
        _logger.LogInformation("[Executor] PolishAsync: mode={Mode}", mode);
        var configured = ParseMode(_options.Polish.Mode);

        // 线上整理会把失败抛出来（Key 无效、超时、限流等）。不能让它穿出状态机：
        // 这里把异常收成 PolishFailedEvent，走既定的 Injecting 分支，缓冲区里的原文原样保留，
        // 用户仍然可以手动复制或重试。
        PolishAttempt attempt;
        try
        {
            attempt = await _buffer.PolishAsync(configured == PolishMode.Light ? mode : configured, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception error)
        {
            _logger.LogWarning(error, "[Executor] PolishAsync threw, falling back to original text");
            Post(new PolishFailedEvent("整理失败，已保留原文"));
            return;
        }

        if (string.IsNullOrWhiteSpace(_buffer.GetFinalText()))
        {
            _logger.LogWarning("[Executor] Polish failed: stale={Stale}, no text", attempt.Stale);
            Post(new PolishFailedEvent(attempt.Stale ? "快照已失效" : "没有可整理文本"));
            return;
        }

        _logger.LogInformation("[Executor] Polish completed: succeeded={Succeeded}, conf={Conf}, length={Len}",
            attempt.Succeeded, attempt.Confidence, _buffer.GetFinalText().Length);
        Post(new PolishCompletedEvent(new PolishResult
        {
            Text = _buffer.GetFinalText(),
            Confidence = attempt.Confidence,
            Mode = configured,
            FellBackToOriginal = !attempt.Succeeded,
        }));
    }

    private async Task InjectAsync(RunInjectionEffect effect, CancellationToken ct)
    {
        _logger.LogInformation("[Executor] InjectAsync: enter={Enter}, requestId={RequestId}", effect.Enter, effect.RequestId);
        var text = _buffer.GetFinalText();
        if (string.IsNullOrWhiteSpace(text))
        {
            _logger.LogWarning("[Executor] Inject: no content to inject");
            Post(new InjectFailedEvent(
                InjectResult.NotDispatched(InjectOutcome.TargetNotFound, "没有可回填的文本。"),
                effect.RequestId));
            return;
        }

        var options = new InjectOptions(
            _options.Output.Paste,
            _options.Output.RestoreClipboardAfterSuccessfulInjection,
            NullIfEmpty(_options.Output.TargetWindowTitle),
            NullIfEmpty(_options.Output.TargetInputName));
        var execution = await _injection.ExecuteAsync(text, options, allowCopyFallback: true, ct)
            .ConfigureAwait(false);
        if (execution.Result.Delivery == InjectDeliveryState.Confirmed && execution.Result.IsSuccess && effect.Enter)
        {
            await _injector.SendEnterAsync(ct).ConfigureAwait(false);
        }

        var eventType = execution.Result.IsSuccess ? "InjectSucceeded"
            : execution.Result.Outcome == InjectOutcome.CopiedForManualPaste ? "InjectCopied"
            : "InjectFailed";
        _logger.LogInformation("[Executor] Inject {EventType}: outcome={Outcome}, textLen={Len}",
            eventType, execution.Result.Outcome, text.Length);

        Post(InjectionEventPublisher.MapTerminalEvent(text, execution));
        foreach (var warning in execution.Warnings)
        {
            Post(new WarningRaisedEvent(warning, TimeSpan.FromSeconds(5), execution.RequestId));
        }
    }

    private async Task SleepAudioAsync(bool unloadModel, CancellationToken ct)
    {
        _capture.PttGate = false;
        _capture.KeywordSpottingEnabled = _options.InputMode == InputMode.VoiceWake;
        if (unloadModel)
            await _asr.UnloadAsync(CancellationToken.None).ConfigureAwait(false);
        await _hotwords.DistillAsync(() => !ct.IsCancellationRequested, ct).ConfigureAwait(false);
    }

    private async Task ShutdownAsync(CancellationToken ct)
    {
        _speech.CancelAll();
        _capture.PttGate = false;
        _capture.KeywordSpottingEnabled = false;
        if (_capture.IsRunning)
        {
            await _capture.StopAsync(ct).ConfigureAwait(false);
        }

        await _asr.UnloadAsync(CancellationToken.None).ConfigureAwait(false);
        Post(new ShutdownCompletedEvent());
    }

    private void Post(PipelineEvent pipelineEvent) => _channel.TryWrite(pipelineEvent);

    private static PolishMode ParseMode(string? mode) =>
        Enum.TryParse<PolishMode>(mode, ignoreCase: true, out var parsed) ? parsed : PolishMode.Light;

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}
