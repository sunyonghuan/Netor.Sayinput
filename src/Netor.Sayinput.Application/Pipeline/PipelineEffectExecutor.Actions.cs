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
        var attempt = await _buffer.PolishAsync(configured == PolishMode.Light ? mode : configured, ct).ConfigureAwait(false);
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
        var flush = await _buffer.FlushAsync(effect.Enter, ct).ConfigureAwait(false);
        if (!flush.HasContent)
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
        var execution = await _injection.ExecuteAsync(flush.Text, options, allowCopyFallback: true, ct)
            .ConfigureAwait(false);
        if (execution.Result.IsSuccess && effect.Enter)
        {
            await _injector.SendEnterAsync(ct).ConfigureAwait(false);
        }

        var eventType = execution.Result.IsSuccess ? "InjectSucceeded"
            : execution.Result.Outcome == InjectOutcome.CopiedForManualPaste ? "InjectCopied"
            : "InjectFailed";
        _logger.LogInformation("[Executor] Inject {EventType}: outcome={Outcome}, textLen={Len}",
            eventType, execution.Result.Outcome, flush.Text.Length);

        Post(MapInjection(flush.Text, execution));
        foreach (var warning in execution.Warnings)
        {
            Post(new WarningRaisedEvent(warning, TimeSpan.FromSeconds(5), execution.RequestId));
        }
    }

    private async Task SleepAudioAsync(CancellationToken ct)
    {
        _capture.PttGate = false;
        _capture.KeywordSpottingEnabled = _options.InputMode == InputMode.VoiceWake;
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

    private static PipelineEvent MapInjection(string text, InjectionExecution execution)
    {
        if (execution.Result.IsSuccess)
        {
            return new InjectSucceededEvent(execution.RequestId);
        }

        if (execution.Result.Outcome == InjectOutcome.CopiedForManualPaste)
        {
            return new InjectCopiedForManualPasteEvent(text, execution.RequestId);
        }

        return new InjectFailedEvent(execution.Result, execution.RequestId);
    }

    private void Post(PipelineEvent pipelineEvent) => _channel.TryWrite(pipelineEvent);

    private static PolishMode ParseMode(string? mode) =>
        Enum.TryParse<PolishMode>(mode, ignoreCase: true, out var parsed) ? parsed : PolishMode.Light;

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}
