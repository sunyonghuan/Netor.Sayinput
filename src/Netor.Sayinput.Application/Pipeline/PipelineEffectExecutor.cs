using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.Injection;
using Netor.Sayinput.Application.Reminders;
using Netor.Sayinput.Application.Services;
using Netor.Sayinput.Application.Speech;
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
    /// <summary>03 §6.1 H2：麦克风采集启动失败的语音提示文案（沿用总纲原文）。</summary>
    internal const string MicOpenFailedCue = "麦克风打不开";

    private readonly AppOptions _options;
    private readonly AppStateMachine _machine;
    private readonly PipelineChannel _channel;
    private readonly IAudioCapture _capture;
    private readonly IAsrEngine _asr;
    private readonly ITextBufferService _buffer;
    private readonly ITranscriptionPreviewSink? _preview;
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
    private readonly IStreamingTranscriptionCoordinator? _streaming;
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
        ILogger<PipelineEffectExecutor>? logger = null,
        ITranscriptionPreviewSink? preview = null,
        IStreamingTranscriptionCoordinator? streaming = null)
    {
        _options = options;
        _machine = machine;
        _channel = channel;
        _capture = capture;
        _asr = asr;
        _buffer = buffer;
        _transcription = transcription;
        _preview = preview;
        _streaming = streaming;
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
        _machine.KeepModelResident = _options.Ptt.KeepModel;
    }


    public async Task ExecuteAsync(PipelineEvent source, TransitionResult result, CancellationToken ct)
    {
        var eventType = source.GetType().Name;
        _logger.LogDebug("[Executor] Begin {Event}: {Prev}→{Next}, effects={Count}, IsSpeaking={IsSpeaking}",
            eventType, result.Previous, result.Next, result.Effects.Count, _machine.Current.IsSpeaking);

        if (source is PttPressedEvent)
            _speech.CancelAll();

        if (source is PttPressedEvent && result.Previous == AppState.Listening && result.Next == AppState.Listening)
        {
            await OpenGateAsync(true, ct).ConfigureAwait(false);
        }

        // 进入 Listening 就是「人开始说话了」的那一刻：这里开会话，
        // 握手（实测约 1.8 s）与说话并行，这就是 L2 相对 L1 的全部差别（语音识别/策划/03 §4）。
        // 模型预热完成才进 Listening，所以 Warming 阶段不会白建一条连接。
        if (result.Next == AppState.Listening && source is PttPressedEvent or WarmupCompletedEvent)
        {
            StartStreaming();
        }

        // 松手后状态机直接进 Polishing 并读缓冲。终稿必须在 RunPolishEffect 之前落盘，
        // 否则整理读到的是上一轮的文本（03 §4.2）。
        var streamed = StreamOutcome.Fallback;
        if (source is PttReleasedEvent && result.Next == AppState.Polishing)
        {
            streamed = await SealStreamingAsync(result.Previous, ct).ConfigureAwait(false);
        }

        // 取消、休眠、退出都是「这次没说完」：不封口、不落缓冲，直接丢掉会话。
        if (source is PttCancelledEvent or SessionCancelledEvent or IdleTimeoutEvent or QuitRequestedEvent)
        {
            await CancelStreamingAsync(ct).ConfigureAwait(false);
        }

        if (source is NagStartedEvent && result.Next == AppState.NagListening)
        {
            await EnsureNagCaptureAsync(ct).ConfigureAwait(false);
        }

        foreach (var effect in result.Effects)
        {
            ct.ThrowIfCancellationRequested();

            // 命令词已经派发了动作，这一轮就不该再去整理和回填：
            // 「发送」会自己投 SendRequested，再跑一遍 RunPolishEffect 等于对着空缓冲整理。
            if (streamed == StreamOutcome.CommandDispatched
                && effect is RunPolishEffect or RunInjectionEffect)
            {
                continue;
            }

            await ExecuteOneAsync(source, result, effect, ct).ConfigureAwait(false);
        }

        if (source is NagAcknowledgedEvent or NagFinishedEvent && result.Next == AppState.Sleeping)
        {
            ReleaseNagCapture(result);
        }

        if (result.Previous == AppState.Transcribing && result.Next == AppState.Listening)
        {
            var drained = 0;
            foreach (var segment in _deferred.Drain())
            {
                drained++;
                Post(new SegmentReadyEvent(segment));
            }

            if (drained > 0)
            {
                _logger.LogDebug("[Executor] Reposted {Count} deferred segment(s) after transcription", drained);
            }

            if (_machine.PendingSend)
            {
                Post(new SendRequestedEvent(_machine.PendingEnter, _machine.PendingSource, _machine.PendingRequestId));
            }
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
            case StandbyAudioEffect:
            case UnloadModelEffect:
                await SleepAudioAsync(effect is UnloadModelEffect, ct).ConfigureAwait(false);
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
        _logger.LogInformation("[Executor] StartCapture: IsRunning={IsRunning}（启动前）", _capture.IsRunning);
        if (!_capture.IsRunning)
        {
            try
            {
                await _capture.StartAsync(ct).ConfigureAwait(false);
                _logger.LogInformation("[Executor] StartCapture: 采集已启动，IsRunning={IsRunning}（启动后）", _capture.IsRunning);
            }
            catch (AudioDeviceUnavailableException ex)
            {
                // 没麦克风 / 选错设备是用户能自己修的问题：除了播报，还把原因显示在面板上，
                // 否则用户只听到一句「麦克风打不开」，不知道是没插还是选错了。
                _logger.LogWarning("[Executor] 没有可用的录音设备：{Reason}", ex.Message);
                _speech.Enqueue(MicOpenFailedCue, CuePriority.Normal);
                Post(new WarningRaisedEvent(ex.Message, TimeSpan.FromSeconds(10)));
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 03 §6.1 H2：采集启动失败语音提示「麦克风打不开」。Enqueue 立即返回，不阻塞采集线程。
                _logger.LogError(ex, "[Executor] 麦克风采集启动失败。");
                _speech.Enqueue(MicOpenFailedCue, CuePriority.Normal);
                return;
            }
        }

        var wake = _options.InputMode == InputMode.VoiceWake;
        _capture.KeywordSpottingEnabled = wake;
        _capture.PttGate = false;
        _logger.LogInformation("[Executor] StartCapture: 完成，PttGate=false, KeywordSpotting={Wake}, IsRunning={IsRunning}", wake, _capture.IsRunning);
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
            released, drainedCount, _machine.Current.IsSpeaking);
        if (released)
        {
            await _ptt.StopAsync(ct).ConfigureAwait(false);
            Post(new PttReleasedEvent(0));
            _logger.LogInformation("[Executor] Warmup finished after PTT release; reposted release event");
        }
        else if (!_ptt.IsActive && _options.InputMode == InputMode.PushToTalk)
        {
            Post(new PttReleasedEvent(0));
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

    /// <summary>
    /// 转写一个 VAD 段。预览层的收尾放在 finally：无论成功、丢弃、命令词还是快祝应答，
    /// 都不能把未定稿草稿留在面板上（04 §4.2.2）。
    /// </summary>
    private async Task TranscribeAsync(AudioSegment segment, AppState from, CancellationToken ct)
    {
        _logger.LogDebug("[Executor] TranscribeAsync: segment {DurationSeconds}s, from={From}", segment.DurationSeconds, from);
        try
        {
            await TranscribeCoreAsync(segment, from, ct).ConfigureAwait(false);
        }
        finally
        {
            // 落进缓冲的路径已由 TextBufferService.Add 在同一把锁里清掉草稿；
            // 这里覆盖的是不落缓冲的分支。重复清一次是幂等的。
            _preview?.Complete();
        }
    }

    private async Task TranscribeCoreAsync(AudioSegment segment, AppState from, CancellationToken ct)
    {
        var outcome = await _transcription.RunAsync(segment, from, ct).ConfigureAwait(false);
        if (from == AppState.NagListening)
        {
            await HandleNagTranscriptAsync(outcome, ct).ConfigureAwait(false);
            return;
        }

        if (outcome is TranscriptionOutcome.Dropped dropped)
        {
            // 以前只记 Reason，日志里 74 条 EngineError 完全同形，看不出是供应商空结果、
            // 会话启动失败还是兜底引擎未加载。Detail 同时进日志和面板，用户与排查都有据可依。
            _logger.LogWarning("[Executor] Transcription dropped: {Reason} / {Detail}", dropped.Reason, dropped.Detail);
            Post(new TranscriptionFailedEvent(dropped.Reason.ToString(), dropped.Detail));
            return;
        }

        var success = (TranscriptionOutcome.Success)outcome;
        var text = success.Result.Text;
        _logger.LogInformation("[Executor] Transcription succeeded: '{Text}', conf={Conf}", text, success.Result.Confidence);
        if (CommandMatcher.Match(text, _options.Commands) is var command
            && command != VoiceCommand.None)
        {
            if (command != VoiceCommand.CancelSession)
                Post(new TranscriptionSucceededEvent(success.Result, segment));
            await DispatchCommandAsync(command, ct).ConfigureAwait(false);
            return;
        }

        // 面板只是显示层：关掉面板不等于关掉回填。以前文本只在 PanelEnabled 时才进缓冲，
        // 关面板后 InjectAsync 读到空文本，报了「找不到目标输入框」，把整条回填链路堵死。
        _buffer.Add(text);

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
                Post(new SendRequestedEvent(false, SendSource.VoiceCommand, Guid.NewGuid().ToString("N")));
                break;
            case VoiceCommand.Sleep:
                Post(new IdleTimeoutEvent("命令词"));
                break;
            case VoiceCommand.CancelSession:
                Post(new SessionCancelledEvent("命令词"));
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
            case VoiceCommand.Backspace:
                _buffer.DeleteLastCharacter();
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

}
