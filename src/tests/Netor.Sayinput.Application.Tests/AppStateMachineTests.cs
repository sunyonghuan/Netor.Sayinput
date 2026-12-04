using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Tests;

[TestClass]
public sealed class AppStateMachineTests
{
    [TestMethod]
    public void VoiceSend_ReturnsToWakeStandbyAndPreservesFailedOutput()
    {
        var machine = StateMachineSamples.Reach(AppState.Listening);
        Assert.AreEqual(AppState.Polishing, machine.Transition(StateMachineSamples.Send(source: SendSource.VoiceCommand)).Next);
        Assert.AreEqual(AppState.Injecting, machine.Transition(new PolishCompletedEvent(new PolishResult { Text = "text", Mode = PolishMode.Light })).Next);
        var end = machine.Transition(new InjectCopiedForManualPasteEvent("text", "req-1", InjectOutcome.TargetNotFound));
        Assert.AreEqual(AppState.Sleeping, end.Next);
        Assert.AreEqual(InjectOutcome.TargetNotFound, machine.Current.OutputFailure);
        Assert.IsFalse(end.Effects.Any(effect => effect is ClearBufferEffect));
    }

    [TestMethod]
    public void PttRelease_ReturnsToStandbyUntilNextPress()
    {
        PipelineEvent[] outcomes = [new InjectSucceededEvent("r"), new InjectCopiedForManualPasteEvent("text", "r"),
            new InjectFailedEvent(InjectResult.NotDispatched(InjectOutcome.TargetNotFound), "r")];
        foreach (var outcome in outcomes)
        {
            var machine = StateMachineSamples.Reach(AppState.Listening);
            Assert.AreEqual(AppState.Polishing, machine.Transition(new PttReleasedEvent(1)).Next);
            machine.Transition(new PolishFailedEvent("empty"));
            Assert.AreEqual(AppState.Sleeping, machine.Transition(outcome).Next);
            Assert.IsFalse(machine.Current.IsSpeaking);
            var pressed = machine.Transition(new PttPressedEvent());
            Assert.AreEqual(AppState.Listening, pressed.Next);
            AssertEffectNames(pressed.Effects, "StartAudioCapture+OpenPttGate", "hot-press");
        }
    }

    [TestMethod]
    [DynamicData(nameof(LegalCases))]
    public void LegalTransition_MatchesContract(
        string id,
        AppState from,
        PipelineEvent evt,
        AppState next,
        string effects,
        bool terminate)
    {
        var machine = StateMachineSamples.Reach(from);
        var result = machine.Transition(evt);

        Assert.IsTrue(result.Accepted, id);
        Assert.AreEqual(from, result.Previous, id);
        Assert.AreEqual(next, result.Next, id);
        Assert.AreEqual(next, machine.Current.Status, id);
        Assert.AreEqual(terminate, result.Terminate, id);
        Assert.IsTrue(result.Previous != result.Next || from == next, id);
        AssertEffectNames(result.Effects, effects, id);
    }

    public static IEnumerable<(string Id, AppState From, PipelineEvent Event, AppState Next, string Effects, bool Terminate)> LegalCases()
    {
        var segment = StateMachineSamples.SegmentReady();
        var send = StateMachineSamples.Send();
        var nag = new NagStartedEvent(StateMachineSamples.Reminder);
        var quit = new QuitRequestedEvent(false);
        var warning = new WarningRaisedEvent("注意", TimeSpan.FromSeconds(2), "req-1");
        yield return ("TC-SM-01", AppState.Bootstrapping, new RuntimeCheckPassedEvent(), AppState.Sleeping, "StartAudioCapture", false);
        yield return ("TC-SM-02", AppState.Bootstrapping, new RuntimeCheckFailedEvent([new MissingAsset("vad", "VAD", "缺少")]), AppState.Degraded, "BroadcastSnapshot", false);
        yield return ("TC-SM-03", AppState.Degraded, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-04", AppState.Sleeping, new PttPressedEvent(), AppState.Warming, "StartAudioCapture+StartWarmup", false);
        yield return ("TC-SM-05", AppState.Sleeping, new WakeWordDetectedEvent("小月", false), AppState.Warming, "StartWarmup+Speak", false);
        yield return ("TC-SM-06", AppState.Sleeping, nag, AppState.NagListening, "BroadcastSnapshot", false);
        yield return ("TC-SM-07", AppState.Warming, new WarmupCompletedEvent(7, 12), AppState.Listening, "StartAudioCapture+OpenPttGate", false);

        yield return ("TC-SM-08", AppState.Warming, new WarmupFailedEvent(7, "fail"), AppState.Sleeping, "Speak", false);
        yield return ("TC-SM-09", AppState.Listening, segment, AppState.Transcribing, "SubmitTranscription", false);
        yield return ("TC-SM-10", AppState.Listening, send, AppState.Polishing, "RunPolish", false);
        yield return ("TC-SM-11", AppState.Listening, new PttReleasedEvent(0.4), AppState.Polishing, "RunPolish", false);
        yield return ("TC-SM-12", AppState.Listening, new EnterReminderEvent(), AppState.Reminding, "ClearBuffer+Speak", false);
        // FR-PTT-09：默认 KeepModel=true，空闲只清缓冲不卸载。
        yield return ("TC-SM-13", AppState.Listening, new IdleTimeoutEvent("idle"), AppState.Sleeping, "ClearBuffer+StandbyAudio", false);
        yield return ("TC-SM-14", AppState.Listening, nag, AppState.NagListening, "BroadcastSnapshot", false);
        yield return ("TC-SM-15", AppState.Transcribing, new TranscriptionSucceededEvent(new TranscriptionResult { Text = "原文" }, StateMachineSamples.Segment), AppState.Listening, "BroadcastSnapshot", false);
        yield return ("TC-SM-16", AppState.Transcribing, new TranscriptionFailedEvent("asr"), AppState.Listening, "BroadcastSnapshot", false);
        yield return ("TC-SM-17", AppState.Transcribing, segment, AppState.Transcribing, "", false);
        yield return ("TC-SM-18", AppState.Polishing, new PolishCompletedEvent(new PolishResult { Text = "书面", Mode = PolishMode.Light }), AppState.Injecting, "RunInjection", false);
        yield return ("TC-SM-19", AppState.Polishing, new PolishFailedEvent("polish"), AppState.Injecting, "RunInjection", false);
        yield return ("TC-SM-20", AppState.Injecting, new InjectSucceededEvent("req-1"), AppState.Listening, "SaveAudio+ClearBuffer", false);
        yield return ("TC-SM-21", AppState.Injecting, new InjectFailedEvent(InjectResult.NotDispatched(InjectOutcome.TargetNotFound), "req-1"), AppState.Listening, "BroadcastSnapshot", false);
        yield return ("TC-SM-22", AppState.Reminding, segment, AppState.Transcribing, "SubmitTranscription", false);
        yield return ("TC-SM-23", AppState.Reminding, send, AppState.Polishing, "RunPolish", false);
        yield return ("TC-SM-24", AppState.Reminding, new ExitToDictationEvent(), AppState.Listening, "BroadcastSnapshot", false);
        yield return ("TC-SM-25", AppState.Reminding, new IdleTimeoutEvent("idle"), AppState.Sleeping, "StandbyAudio", false);
        yield return ("TC-SM-26", AppState.NagListening, segment, AppState.Transcribing, "SubmitTranscription", false);
        yield return ("TC-SM-55", AppState.Transcribing, new NagUtteranceEvent(), AppState.NagListening, "BroadcastSnapshot", false);
        yield return ("TC-SM-27", AppState.NagListening, new NagAcknowledgedEvent(), AppState.Sleeping, "StandbyAudio", false);
        yield return ("TC-SM-28", AppState.NagListening, new NagFinishedEvent(false), AppState.Sleeping, "StandbyAudio", false);
        yield return ("TC-SM-29", AppState.Sleeping, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-30", AppState.Listening, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-31", AppState.Stopping, new ShutdownCompletedEvent(), AppState.Stopping, "", true);
        yield return ("TC-SM-32", AppState.Warming, segment, AppState.Warming, "", false);
        yield return ("TC-SM-33", AppState.Transcribing, send, AppState.Transcribing, "", false);
        yield return ("TC-SM-34", AppState.Injecting, segment, AppState.Injecting, "", false);
        yield return ("TC-SM-35", AppState.Warming, new PttReleasedEvent(0.2), AppState.Warming, "", false);
        yield return ("TC-SM-36", AppState.Warming, new PttCancelledEvent("short"), AppState.Warming, "", false);
        yield return ("TC-SM-37", AppState.Listening, new PttCancelledEvent("watchdog"), AppState.Polishing, "RunPolish", false);
        yield return ("TC-SM-38", AppState.Transcribing, new PttReleasedEvent(0.5), AppState.Transcribing, "", false);
        yield return ("TC-SM-39", AppState.Transcribing, new PttCancelledEvent("short"), AppState.Transcribing, "", false);
        yield return ("TC-SM-40", AppState.Polishing, segment, AppState.Polishing, "", false);
        yield return ("TC-SM-41", AppState.Warming, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-42", AppState.Listening, new PttPressedEvent(), AppState.Listening, "", false);
        yield return ("TC-SM-43", AppState.Transcribing, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-44", AppState.Polishing, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-45", AppState.Injecting, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-46", AppState.Reminding, nag, AppState.NagListening, "BroadcastSnapshot", false);
        yield return ("TC-SM-47", AppState.Reminding, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-48", AppState.NagListening, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-50", AppState.Injecting, new InjectCopiedForManualPasteEvent("文本", "req-1"), AppState.Listening, "BroadcastSnapshot", false);
        foreach (var state in new[]
        {
            AppState.Sleeping, AppState.Warming, AppState.Listening, AppState.Transcribing,
            AppState.Polishing, AppState.Injecting, AppState.Reminding, AppState.NagListening,
        })
        {
            yield return ("TC-SM-51-" + state, state, warning, state, "", false);
        }

        yield return ("TC-SM-52", AppState.Warming, new WarmupStartedEvent(42), AppState.Warming, "", false);
        // 收尾必须永远可达：Faulted 以前没有任何出边，一旦落到故障态托盘「退出」和命令词「退出」全部失效。
        yield return ("TC-SM-53", AppState.Faulted, quit, AppState.Stopping, "BeginShutdown", false);
        yield return ("TC-SM-54", AppState.Bootstrapping, quit, AppState.Stopping, "BeginShutdown", false);
    }

    [TestMethod]
    public void WarmupCompleted_PttSource_OpensGateAndListens()
    {
        var machine = new AppStateMachine();
        machine.Transition(new RuntimeCheckPassedEvent());
        machine.Transition(new PttPressedEvent());

        var result = machine.Transition(new WarmupCompletedEvent(7, 12));

        Assert.IsTrue(result.Accepted);
        Assert.AreEqual(AppState.Listening, result.Next);
        AssertEffectNames(result.Effects, "StartAudioCapture+OpenPttGate", "WarmupCompleted-Ptt");
    }

    [TestMethod]
    public void WarmupCompleted_StartupSource_SleepsAndSpeaks()
    {
        var machine = new AppStateMachine();
        machine.Transition(new RuntimeCheckPassedEvent());
        machine.Transition(new WarmupRequestedEvent());

        var result = machine.Transition(new WarmupCompletedEvent(7, 12));

        Assert.IsTrue(result.Accepted);
        Assert.AreEqual(AppState.Sleeping, result.Next);
        // 启动预热完成补播报「模型加载完成」，复用唤醒路径文案。
        AssertEffectNames(result.Effects, "Speak", "WarmupCompleted-Startup");
        Assert.IsFalse(machine.PttGate);
    }

    [TestMethod]
    public void WarmupCompleted_WakeSource_OpensGateAndListens()
    {
        var machine = new AppStateMachine();
        machine.Transition(new RuntimeCheckPassedEvent());
        machine.Transition(new WakeWordDetectedEvent("小月", false));

        var result = machine.Transition(new WarmupCompletedEvent(7, 12));

        Assert.IsTrue(result.Accepted);
        Assert.AreEqual(AppState.Listening, result.Next);
        // 唤醒路径已经在 WakeWordDetectedEvent 中播报「我来了/我在」，预热完成不再叠一句
        // 「模型加载完成」，只开闸放行后续语音。
        AssertEffectNames(result.Effects, "StartAudioCapture+OpenPttGate", "WarmupCompleted-Wake");
    }

    [TestMethod]
    public void PttPressed_EnsuresCaptureStartedBeforeWarmup()
    {
        // 03 §6.1：按下先判活采集流，未跑则启动。效果须含 StartAudioCapture，由执行器幂等重启。
        var machine = new AppStateMachine();
        machine.Transition(new RuntimeCheckPassedEvent());

        var result = machine.Transition(new PttPressedEvent());

        Assert.IsTrue(result.Accepted);
        Assert.AreEqual(AppState.Warming, result.Next);
        AssertEffectNames(result.Effects, "StartAudioCapture+StartWarmup", "PttPressed-EnsureCapture");
        Assert.IsTrue(machine.AudioCaptureRunning);
    }

    [TestMethod]
    public void IdleTimeout_KeepModelResident_DoesNotUnload()
    {
        // FR-PTT-09：KeepModel=true（默认）空闲只清缓冲，不卸载模型。
        var machine = StateMachineSamples.Reach(AppState.Listening);
        machine.KeepModelResident = true;

        var result = machine.Transition(new IdleTimeoutEvent("idle"));

        Assert.IsTrue(result.Accepted);
        Assert.AreEqual(AppState.Sleeping, result.Next);
        AssertEffectNames(result.Effects, "ClearBuffer+StandbyAudio", "IdleTimeout-KeepModel");
    }

    [TestMethod]
    public void IdleTimeout_KeepModelOff_UnloadsModel()
    {
        // KeepModel=false 时 IdleUnloadSeconds 生效，空闲卸载模型。
        var machine = StateMachineSamples.Reach(AppState.Listening);
        machine.KeepModelResident = false;

        var result = machine.Transition(new IdleTimeoutEvent("idle"));

        Assert.IsTrue(result.Accepted);
        Assert.AreEqual(AppState.Sleeping, result.Next);
        AssertEffectNames(result.Effects, "ClearBuffer+UnloadModel", "IdleTimeout-Unload");
    }





    [TestMethod]
    [DataRow(AppState.Transcribing)]
    [DataRow(AppState.Polishing)]
    [DataRow(AppState.Injecting)]
    public void IdleTimeout_InterruptsActiveWork(AppState state)
    {
        var machine = StateMachineSamples.Reach(state);
        var result = machine.Transition(new IdleTimeoutEvent("test"));
        Assert.IsTrue(result.Accepted);
        Assert.AreEqual(AppState.Sleeping, result.Next);
        Assert.IsTrue(result.Effects.Any(effect => effect is ClearBufferEffect));
        Assert.IsTrue(result.Effects.Any(effect => effect is OpenPttGateEffect(false)));
    }

    [TestMethod]
    [DataRow(AppState.Listening)]
    [DataRow(AppState.Transcribing)]
    [DataRow(AppState.Polishing)]
    [DataRow(AppState.Injecting)]
    public void CancelSession_ClearsDraftAndClosesCapture(AppState state)
    {
        var machine = StateMachineSamples.Reach(state);
        var result = machine.Transition(new SessionCancelledEvent("test"));
        Assert.IsTrue(result.Accepted);
        Assert.AreEqual(AppState.Sleeping, result.Next);
        Assert.IsTrue(result.Effects.Any(effect => effect is ClearBufferEffect));
        Assert.IsTrue(result.Effects.Any(effect => effect is OpenPttGateEffect(false)));
    }
    [TestMethod]
    public void WarmupFailed_FirstFailureSpeaks_ThenDeduplicates()
    {
        // 模型加载确认失败后只播报一次“模型加载失败”，之后连续失败不再重复播报，
        // 直到模型成功加载（WarmupCompleted）重置后下次失败才再次播报。
        var machine = new AppStateMachine();
        machine.Transition(new RuntimeCheckPassedEvent());

        machine.Transition(new WarmupRequestedEvent());
        var first = machine.Transition(new WarmupFailedEvent(1, "fail"));
        Assert.IsTrue(first.Accepted);
        Assert.AreEqual(AppState.Sleeping, first.Next);
        AssertEffectNames(first.Effects, "Speak", "first-failure");

        machine.Transition(new WarmupRequestedEvent());
        var second = machine.Transition(new WarmupFailedEvent(2, "fail"));
        Assert.IsTrue(second.Accepted);
        Assert.AreEqual(AppState.Sleeping, second.Next);
        Assert.HasCount(0, second.Effects);

        // 成功加载后重置去重状态。
        machine.Transition(new WarmupRequestedEvent());
        var completed = machine.Transition(new WarmupCompletedEvent(3, 5));
        Assert.AreEqual(AppState.Sleeping, completed.Next);

        machine.Transition(new WarmupRequestedEvent());
        var afterSuccess = machine.Transition(new WarmupFailedEvent(4, "fail"));
        Assert.IsTrue(afterSuccess.Accepted);
        AssertEffectNames(afterSuccess.Effects, "Speak", "failure-after-success");
    }

    private static void AssertEffectNames(IReadOnlyList<PipelineEffect> actual, string expected, string id)
    {
        if (expected.Length == 0)
        {
            Assert.HasCount(0, actual);
            return;
        }

        var names = expected.Split('+');
        Assert.HasCount(names.Length, actual);
        for (var i = 0; i < names.Length; i++)
        {
            var actualName = actual[i].GetType().Name;
            Assert.IsTrue(actualName.EndsWith("Effect", StringComparison.Ordinal), id);
            Assert.AreEqual(names[i], actualName[..^"Effect".Length], id);
        }
    }
}
