using System.Text.Json;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// realtime 双工协议 v1 下行载荷 JSON 往返（05 §3–§6、§8）。纯逻辑测试，不开管道、不起子进程。
/// 本文件是 RealtimePayloadJsonTests 的 partial 扩展，只覆盖下行（0x90–0x99）；
/// 上行用例见同目录 RealtimePayloadJsonTests.cs。
/// 全部经 RealtimeJsonContext 源生成 JsonTypeInfo 序列化/反序列化，禁止运行时反射（AOT 兼容）。
/// </summary>
public sealed partial class RealtimePayloadJsonTests
{
    // ---------- 下行载荷往返（05 §4 帧表） ----------

    [TestMethod]
    public void ProcessStatePayload_Roundtrip_PreservesStateProgressMessage()
    {
        // warming：progress / message 均有值时原样保持（§3）。
        var warming = new ProcessStatePayload
        {
            State = "warming",
            Progress = 0.5,
            Message = "模型加载中",
        };
        var restored = Roundtrip(warming, RealtimeJsonContext.Default.ProcessStatePayload);
        Assert.AreEqual("warming", restored.State);
        Assert.AreEqual(0.5, restored.Progress);
        Assert.AreEqual("模型加载中", restored.Message);

        // unavailable：可空字段为 null 时按 WhenWritingNull 省略（§8 上下文配置）。
        var unavailable = new ProcessStatePayload { State = "unavailable" };
        var json = JsonSerializer.Serialize(unavailable, RealtimeJsonContext.Default.ProcessStatePayload);
        Assert.IsFalse(json.Contains("\"progress\""), "null progress 应省略");
        Assert.IsFalse(json.Contains("\"message\""), "null message 应省略");
        var restoredUnavailable = JsonSerializer.Deserialize(json, RealtimeJsonContext.Default.ProcessStatePayload);
        Assert.IsNotNull(restoredUnavailable);
        Assert.AreEqual("unavailable", restoredUnavailable.State);
        Assert.IsNull(restoredUnavailable.Progress);
        Assert.IsNull(restoredUnavailable.Message);
    }

    [TestMethod]
    public void ReadyPayload_Roundtrip_PreservesEngineAndCapabilities()
    {
        var payload = new ReadyPayload
        {
            SessionId = SessionId,
            Engine = "qwen-realtime",
            Capabilities = new RealtimeCapabilitiesPayload
            {
                PlaybackAck = true,
                PlaybackReference = false,
                InputAudio = true,
                OutputAudio = true,
            },
        };

        var restored = Roundtrip(payload, RealtimeJsonContext.Default.ReadyPayload);

        Assert.AreEqual(SessionId, restored.SessionId);
        Assert.AreEqual("qwen-realtime", restored.Engine);
        Assert.IsNotNull(restored.Capabilities);
        Assert.IsTrue(restored.Capabilities.PlaybackAck);
        Assert.IsFalse(restored.Capabilities.PlaybackReference);
        Assert.IsTrue(restored.Capabilities.InputAudio);
        Assert.IsTrue(restored.Capabilities.OutputAudio);
    }

    [TestMethod]
    public void RealtimeCapabilitiesPayload_Roundtrip_PreservesFourFlags()
    {
        // 四键混合真假值，验证每个布尔独立往返、不互相串位（§4）。
        var payload = new RealtimeCapabilitiesPayload
        {
            PlaybackAck = false,
            PlaybackReference = true,
            InputAudio = false,
            OutputAudio = true,
        };

        var restored = Roundtrip(payload, RealtimeJsonContext.Default.RealtimeCapabilitiesPayload);

        Assert.IsFalse(restored.PlaybackAck);
        Assert.IsTrue(restored.PlaybackReference);
        Assert.IsFalse(restored.InputAudio);
        Assert.IsTrue(restored.OutputAudio);
    }

    [TestMethod]
    public void CaptionPayload_Roundtrip_PreservesSeqPhaseText()
    {
        var payload = new CaptionPayload
        {
            SessionId = SessionId,
            ResponseId = ResponseId,
            TurnId = TurnId,
            Seq = 3,
            Phase = "final",
            Text = "今天天气不错。",
        };

        var restored = Roundtrip(payload, RealtimeJsonContext.Default.CaptionPayload);

        Assert.AreEqual(SessionId, restored.SessionId);
        Assert.AreEqual(ResponseId, restored.ResponseId);
        Assert.AreEqual(TurnId, restored.TurnId);
        Assert.AreEqual(3, restored.Seq);
        Assert.AreEqual("final", restored.Phase);
        Assert.AreEqual("今天天气不错。", restored.Text);
    }

    [TestMethod]
    public void OutputInterruptedPayload_Roundtrip_PreservesIdsAndReason()
    {
        var payload = new OutputInterruptedPayload
        {
            SessionId = SessionId,
            ResponseId = ResponseId,
            TurnId = TurnId,
            Reason = "userSpeech",
        };

        var restored = Roundtrip(payload, RealtimeJsonContext.Default.OutputInterruptedPayload);

        Assert.AreEqual(SessionId, restored.SessionId);
        Assert.AreEqual(ResponseId, restored.ResponseId);
        Assert.AreEqual(TurnId, restored.TurnId);
        // reason 按不透明字符串处理，不做取值枚举校验（DTO 注释）。
        Assert.AreEqual("userSpeech", restored.Reason);
    }

    [TestMethod]
    public void ResponseDonePayload_Roundtrip_PreservesStatus()
    {
        var payload = new ResponseDonePayload
        {
            SessionId = SessionId,
            ResponseId = ResponseId,
            Status = "completed",
        };

        var restored = Roundtrip(payload, RealtimeJsonContext.Default.ResponseDonePayload);

        Assert.AreEqual(SessionId, restored.SessionId);
        Assert.AreEqual(ResponseId, restored.ResponseId);
        Assert.AreEqual("completed", restored.Status);
    }

    [TestMethod]
    public void ToolCallPayload_Roundtrip_ArgumentsStayJsonText()
    {
        const string argumentsJson = """{"text":"你好","count":2}""";
        var payload = new ToolCallPayload
        {
            SessionId = SessionId,
            ResponseId = ResponseId,
            CallId = "c0123456789abcdef0123456789abcdef",
            Name = "send_text",
            Arguments = argumentsJson,
        };

        var json = JsonSerializer.Serialize(payload, RealtimeJsonContext.Default.ToolCallPayload);
        // arguments 是字符串承载的 JSON 文本（非 JsonElement，§4），线上应为转义后的 JSON 字符串。
        StringAssert.Contains(json, "\"arguments\":\"{");

        var restored = Roundtrip(payload, RealtimeJsonContext.Default.ToolCallPayload);
        Assert.AreEqual(SessionId, restored.SessionId);
        Assert.AreEqual(ResponseId, restored.ResponseId);
        Assert.AreEqual("c0123456789abcdef0123456789abcdef", restored.CallId);
        Assert.AreEqual("send_text", restored.Name);
        Assert.AreEqual(argumentsJson, restored.Arguments);
    }

    [TestMethod]
    public void FailedPayload_Roundtrip_PreservesCodeAndRecoverable()
    {
        // 可恢复失败：携带 sessionId，code 在实时码段 2001–2009（§4）。
        var recoverable = new FailedPayload
        {
            SessionId = SessionId,
            Code = 2001,
            Message = "上游连接失败",
            Recoverable = true,
        };
        var restored = Roundtrip(recoverable, RealtimeJsonContext.Default.FailedPayload);
        Assert.AreEqual(SessionId, restored.SessionId);
        Assert.AreEqual(2001, restored.Code);
        Assert.AreEqual("上游连接失败", restored.Message);
        Assert.IsTrue(restored.Recoverable);

        // 版本不兼容（2005）：无法解析 sessionId 时为 null，写出省略，读回仍为 null（§6）。
        var fatal = new FailedPayload
        {
            SessionId = null,
            Code = 2005,
            Message = "协议版本不兼容",
            Recoverable = false,
        };
        var json = JsonSerializer.Serialize(fatal, RealtimeJsonContext.Default.FailedPayload);
        Assert.IsFalse(json.Contains("\"sessionId\""), "null sessionId 应省略");
        var restoredFatal = JsonSerializer.Deserialize(json, RealtimeJsonContext.Default.FailedPayload);
        Assert.IsNotNull(restoredFatal);
        Assert.IsNull(restoredFatal.SessionId);
        Assert.AreEqual(2005, restoredFatal.Code);
        Assert.IsFalse(restoredFatal.Recoverable);
    }

    [TestMethod]
    public void ClosedPayload_Roundtrip_PreservesReasonAndDropCounters()
    {
        var payload = new ClosedPayload
        {
            SessionId = SessionId,
            Reason = "completed",
            InputDropped = 12,
            OutputDropped = 34,
        };

        var restored = Roundtrip(payload, RealtimeJsonContext.Default.ClosedPayload);

        Assert.AreEqual(SessionId, restored.SessionId);
        Assert.AreEqual("completed", restored.Reason);
        Assert.AreEqual(12L, restored.InputDropped);
        Assert.AreEqual(34L, restored.OutputDropped);
    }

    [TestMethod]
    public void PongPayload_Roundtrip_ProducesEmptyObject()
    {
        // 0x99 协议规定载荷为空；本类型仅为载荷体系完整性保留，序列化应为 {}。
        var json = JsonSerializer.Serialize(new PongPayload(), RealtimeJsonContext.Default.PongPayload);
        Assert.AreEqual("{}", json);

        var restored = JsonSerializer.Deserialize(json, RealtimeJsonContext.Default.PongPayload);
        Assert.IsNotNull(restored);
    }

    // ---------- capabilities 缺键与未知键行为（按 DTO 实际定义断言） ----------

    [TestMethod]
    public void Capabilities_MissingRequiredKey_ThrowsJsonException()
    {
        // 四键在 DTO 中均为 C# required 属性，源生成元数据标记 IsRequired；
        // 缺任一键应抛 JsonException，而不是静默取布尔默认值 false。
        string[] keys = ["playbackAck", "playbackReference", "inputAudio", "outputAudio"];
        foreach (var missing in keys)
        {
            var parts = keys.Where(k => k != missing).Select(k => $"\"{k}\":true");
            var json = "{" + string.Join(",", parts) + "}";
            Assert.ThrowsException<JsonException>(
                () => JsonSerializer.Deserialize(json, RealtimeJsonContext.Default.RealtimeCapabilitiesPayload),
                $"缺少必填键 {missing} 时应抛 JsonException");
        }
    }

    [TestMethod]
    public void Capabilities_UnknownKey_IsIgnored()
    {
        // §4：未知键忽略。附加未来能力键不影响四布尔键解析。
        var json = $$"""
            {"playbackAck":true,"playbackReference":false,"inputAudio":true,"outputAudio":false,"futureFeature":true}
            """;

        var restored = JsonSerializer.Deserialize(json, RealtimeJsonContext.Default.RealtimeCapabilitiesPayload);

        Assert.IsNotNull(restored);
        Assert.IsTrue(restored.PlaybackAck);
        Assert.IsFalse(restored.PlaybackReference);
        Assert.IsTrue(restored.InputAudio);
        Assert.IsFalse(restored.OutputAudio);
    }

    // ---------- 小驼峰键名抽查（§3：显式 JsonPropertyName，不依赖命名策略） ----------

    [TestMethod]
    public void Capabilities_UsesCamelCaseKeys()
    {
        var json = JsonSerializer.Serialize(
            new RealtimeCapabilitiesPayload
            {
                PlaybackAck = true,
                PlaybackReference = true,
                InputAudio = true,
                OutputAudio = true,
            },
            RealtimeJsonContext.Default.RealtimeCapabilitiesPayload);

        // 抽查小驼峰键：playbackAck 等四键；不得出现 PascalCase。
        StringAssert.Contains(json, "\"playbackAck\":true");
        StringAssert.Contains(json, "\"playbackReference\":true");
        StringAssert.Contains(json, "\"inputAudio\":true");
        StringAssert.Contains(json, "\"outputAudio\":true");
        Assert.IsFalse(json.Contains("\"PlaybackAck\""), "键名不应为 PascalCase：PlaybackAck");
    }
}