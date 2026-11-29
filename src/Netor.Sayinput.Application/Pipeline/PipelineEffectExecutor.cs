using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.Injection;
using Netor.Sayinput.Application.Reminders;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Pipeline;

/// <summary>
/// 把转移效果落到采集、转写、整理和注入。事件只用 TryWrite，避免堵住唯一的读取循环。
/// 播报进队列后立刻返回，不在这里等待出声。
/// </summary>
public sealed partial class PipelineEffectExecutor : IPipelineEffectExecutor
{
    private readonly AppOptions _options;
    private readonly AppStateMachine _machine;
    private readonly PipelineChannel _channel;
    private readonly IAudioCapture _capture;
    private readonly IAsrEngine _asr;
    private readonly ITextBufferService _buffer;
    private readonly TranscriptionPipeline _transcription;
    private readonly WarmupCoordinator _warmup;
    private readonly TextInjectionCoordinator _injection;
    private readonly ITextInjector _injector;
    private readonly IHotwordProvider _hotwords;
    private readonly DeferredSegmentQueue _deferred;
    private readonly IPttSessionOrchestrator _ptt;
    private readonly IWakeActivator _wake;
    private readonly ICrashDumpSink _dump;
    private readonly NagCoordinator _nag;
    private readonly ISpeechService _speech;
    private readonly ILogger<PipelineEffectExecutor> _logger;


    public PipelineEffectExecutor(
        AppOptions options,
        AppStateMachine machine,
        PipelineChannel channel,
        IAudioCapture capture,
        IAsrEngine asr,
        ITextBufferService buffer,
        TranscriptionPipeline transcription,
        WarmupCoordinator warmup,
        TextInjectionCoordinator injection,
        ITextInjector injector,
        IHotwordProvider hotwords,
        DeferredSegmentQueue deferred,
        IPttSessionOrchestrator ptt,
        IWakeActivator wake,
        ICrashDumpSink dump,
        NagCoordinator nag,
        ISpeechService speech,
        ILogger<PipelineEffectExecutor>? logger = null)

    {
        _options = options;
        _machine = machine;
        _channel = channel;
        _capture = capture;
        _asr = asr;
        _buffer = buffer;
        _transcription = transcription;
        _warmup = warmup;
        _injection = injection;
        _injector = injector;
        _hotwords = hotwords;
        _deferred = deferred;
        _ptt = ptt;
        _wake = wake;
        _dump = dump;
        ArgumentNullException.ThrowIfNull(nag);
        ArgumentNullException.ThrowIfNull(speech);
        _nag = nag;
        _speech = speech;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<PipelineEffectExecutor>.Instance;


    public async Task ExecuteAsync(PipelineEvent source, TransitionResult result, CancellationToken ct)
    {
        var eventType = source.GetType().Name;
        _logger.LogDebug("[Executor] Begin {Event}: {Prev}→{Next}, effects={Count}, IsSpeaking={IsSpeaking}",
            eventType, result.Previous, result.Next, result.Effects.Count, _machine.IsSpeaking);

        if (source is PttPressedEvent)
            _speech.CancelAll();

        if (source is PttPressedEvent && result.Previous == AppState.Listening && result.Next == AppState.Listening)
        {
            await OpenGateAsync(true, ct).ConfigureAwait(false);
        }



        if (source is NagStartedEvent && result.Next == AppState.NagListening)
        {
            await EnsureNagCaptureAsync(ct).ConfigureAwait(false);
        }
        foreach (var effect in result.Effects)
        {
            ct.ThrowIfCancellationRequested();
            await ExecuteOneAsync(source, result, effect, ct).ConfigureAwait(false);
        }

        if (source is NagAcknowledgedEvent or NagFinishedEvent && result.Next == AppState.Sleeping)
        {
            ReleaseNagCapture(result);
        }

        if (result.Previous == AppState.Transcribing
            && result.Next == AppState.Listening
            && _machine.PendingSend)
        {
            Post(new SendRequestedEvent(_machine.PendingEnter, _machine.PendingSource, _machine.PendingRequestId));
        }
    }

    private async Task ExecuteOneAsync(
        PipelineEvent source,
        TransitionResult result,
        PipelineEffect effect,
        CancellationToken ct)
    {
        switch (effect)
        {
            case StartAudioCaptureEffect:
                await StartCaptureAsync(ct).ConfigureAwait(false);
                break;
            case StopAudioCaptureEffect:
                _capture.PttGate = false;
                _capture.KeywordSpottingEnabled = false;
                await _capture.StopAsync(ct).ConfigureAwait(false);
                break;
            case OpenPttGateEffect open:
                await OpenGateAsync(open.Open, ct).ConfigureAwait(false);
                break;
            case StartWarmupEffect:
                await WarmupAsync(source, ct).ConfigureAwait(false);
                break;
            case SubmitTranscriptionEffect submit:
                await TranscribeAsync(submit.Segment, result.Previous, ct).ConfigureAwait(false);
                break;
            case RunPolishEffect polish:
                await PolishAsync(polish.Mode, ct).ConfigureAwait(false);
                break;
            case RunInjectionEffect inject:
                await InjectAsync(inject, ct).ConfigureAwait(false);
                break;
            case ClearBufferEffect:
                _buffer.Clear();
                _deferred.Clear();
                break;
            case UnloadModelEffect:
                await SleepAudioAsync(ct).ConfigureAwait(false);
                break;
            case BeginShutdownEffect:
                await ShutdownAsync(ct).ConfigureAwait(false);
                break;
            case WriteDumpEffect dump:
                _dump.Write(dump.Error);
                break;
            case SpeakEffect speak:
                _speech.Enqueue(speak.Text, speak.Priority);
                break;
            case SaveAudioEffect:
                _hotwords.RecordSent(_buffer.GetFinalText());
                break;
        }
    }

    private async Task StartCaptureAsync(CancellationToken ct)
    {
        await _wake.PrepareAsync(ct).ConfigureAwait(false);
        if (!_capture.IsRunning)
        {
            await _capture.StartAsync(ct).ConfigureAwait(false);
        }

        var wake = _options.InputMode == InputMode.VoiceWake;
        _capture.KeywordSpottingEnabled = wake;
        _capture.PttGate = false;
    }

    private async Task OpenGateAsync(bool open, CancellationToken ct)
    {
        if (!open)
        {
            _logger.LogDebug("[Executor] OpenGate(false): closing PTT gate");
            _capture.PttGate = false;
            _capture.KeywordSpottingEnabled = _options.InputMode == InputMode.VoiceWake;
            return;
        }

        var released = _machine.TakeWarmupRelease();
        _capture.PttGate = !released;
        _capture.KeywordSpottingEnabled = false;
        var drainedCount = 0;
        foreach (var segment in _deferred.Drain())
        {
            drainedCount++;
            Post(new SegmentReadyEvent(segment));
        }

        _logger.LogInformation("[Executor] OpenGate(true): released={Released}, drained={Count}, IsSpeaking={IsSpeaking}",
            released, drainedCount, _machine.IsSpeaking);

        if (released)
        {
            await _ptt.StopAsync(ct).ConfigureAwait(false);
        }
    }



    private async Task WarmupAsync(PipelineEvent source, CancellationToken ct)
    {
        if (source is PttPressedEvent)
        {
            var started = _ptt.TryStart();
            _logger.LogInformation("[Executor] WarmupAsync → TryStart={Started}", started);
        }

        var begun = _warmup.Begin();
        Post(new WarmupStartedEvent(begun.Token));
        _logger.LogDebug("[Executor] Warmup token={Token}", begun.Token);
        var ok = await _warmup.WaitAsync(begun.Token, ct).ConfigureAwait(false);
        Post(ok
            ? new WarmupCompletedEvent(begun.Token, 0)
            : new WarmupFailedEvent(begun.Token, "模型加载失败"));
        _logger.LogInformation("[Executor] Warmup completed={Ok}, token={Token}", ok, begun.Token);
    }


    private async Task TranscribeAsync(AudioSegment segment, AppState from, CancellationToken ct)
    {
        _logger.LogDebug("[Executor] TranscribeAsync: segment {DurationMs}ms, from={From}", segment.DurationMs, from);
        var outcome = await _transcription.RunAsync(segment, from, ct).ConfigureAwait(false);
        if (from == AppState.NagListening)
        {
            await HandleNagTranscriptAsync(outcome, ct).ConfigureAwait(false);
            return;
        }

        if (outcome is TranscriptionOutcome.Dropped dropped)
        {
            _logger.LogWarning("[Executor] Transcription dropped: {Reason}", dropped.Reason);
            Post(new TranscriptionFailedEvent(dropped.Reason.ToString()));
            return;
        }

        var success = (TranscriptionOutcome.Success)outcome;
        var text = success.Result.Text;
        _logger.LogInformation("[Executor] Transcription succeeded: '{Text}', conf={Conf}", text, success.Result.Confidence);
        if (_options.InputMode == InputMode.VoiceWake
            && CommandMatcher.Match(text, _options.Commands) is var command
            && command != VoiceCommand.None)
        {
            Post(new TranscriptionSucceededEvent(success.Result, segment));
            await DispatchCommandAsync(command, ct).ConfigureAwait(false);
            return;
        }

        if (_options.Ui.PanelEnabled)
        {
            _buffer.Add(text);
        }

        Post(new TranscriptionSucceededEvent(success.Result, segment));
        if (!_options.Ui.PanelEnabled)
        {
            Post(new SendRequestedEvent(_options.Ptt.AutoEnter, SendSource.VoiceCommand, Guid.NewGuid().ToString("N")));
        }
    }


    private async Task DispatchCommandAsync(VoiceCommand command, CancellationToken ct)
    {
        switch (command)
        {
            case VoiceCommand.Send:
                Post(new SendRequestedEvent(_options.Output.AutoEnter, SendSource.VoiceCommand, Guid.NewGuid().ToString("N")));
                break;
            case VoiceCommand.ConfirmDialog:
                await _injector.ClickPermissionButtonAsync(null, ct).ConfigureAwait(false);
                break;
            case VoiceCommand.Polish:
                await _buffer.PolishAsync(ParseMode(_options.Polish.Mode), ct).ConfigureAwait(false);
                break;
            case VoiceCommand.Sleep:
                Post(new IdleTimeoutEvent("命令词"));
                break;
            case VoiceCommand.Quit:
                Post(new QuitRequestedEvent(true));
                break;
            case VoiceCommand.ToDictation:
                Post(new ExitToDictationEvent());
                break;
            case VoiceCommand.Undo:
                await UndoAsync(ct).ConfigureAwait(false);
                break;
            case VoiceCommand.Clear:
                _buffer.Clear();
                break;
        }
    }

    private async Task UndoAsync(CancellationToken ct)
    {
        var undone = _buffer.Undo();
        if (undone is null || undone.CharacterCount <= 0)
        {
            return;
        }

        await _injector.SendBackspaceAsync(undone.CharacterCount, ct).ConfigureAwait(false);
    }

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
