using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// realtime 双工协议 v1 上行载荷 JSON 往返（05 §3–§5、§8）。纯逻辑测试，不开管道、不起子进程。
/// 全部经 RealtimeJsonContext 源生成 JsonTypeInfo 序列化/反序列化，禁止运行时反射（AOT 兼容）。
/// 本文件只覆盖上行（0x10–0x18）；下行用例由后续任务补另一 partial 文件。
/// </summary>
[TestClass]
public sealed partial class RealtimePayloadJsonTests
{
    /// <summary>合法 sessionId：32 位小写十六进制 ASCII（05 §2）。</summary>
    private const string SessionId = "0123456789abcdef0123456789abcdef";

    /// <summary>合法 responseId：r + 8 位十进制（05 §2）。</summary>
    private const string ResponseId = "r00000042";

    /// <summary>合法 turnId：t + 8 位十进制（05 §2）。</summary>
    private const string TurnId = "t00000007";

    /// <summary>示例工具 JSON Schema：验证 parameters 以 JSON 对象原样保持（非字符串）。</summary>
    private const string ToolSchemaJson =
        """{"type":"object","properties":{"text":{"type":"string"},"count":{"type":"integer","minimum":1}},"required":["text"]}""";

    // ---------- 上行载荷往返（05 §4 帧表） ----------
    [TestMethod]
    public void SessionOpenPayload_Roundtrip_PreservesAllFields()
    {
        var payload = new SessionOpenPayload
        {
            SessionId = SessionId,
            VoiceId = "voice-abc",
            OutputEnabled = true,
            Instructions = "整理为书面语",
            Tools = [BuildTool("send_text", ToolSchemaJson)],
        };

        var restored = Roundtrip(payload, RealtimeJsonContext.Default.SessionOpenPayload);

        Assert.AreEqual(1, restored.ProtocolVersion);
        Assert.AreEqual(SessionId, restored.SessionId);
        Assert.AreEqual("voice-abc", restored.VoiceId);
        Assert.IsTrue(restored.OutputEnabled);
        Assert.AreEqual("整理为书面语", restored.Instructions);
        // inputAudio 默认即协议固定值（§4）。
        Assert.AreEqual(16000, restored.InputAudio.SampleRate);
        Assert.AreEqual(1, restored.InputAudio.Channels);
        Assert.AreEqual("pcm_s16le", restored.InputAudio.Format);
        Assert.AreEqual(20, restored.InputAudio.ChunkMs);
        Assert.AreEqual(1, restored.Tools.Count);
        Assert.AreEqual("send_text", restored.Tools[0].Name);
        Assert.AreEqual(ToolSchemaJson, restored.Tools[0].Parameters.GetRawText());
    }

    [TestMethod]
    public void RealtimeToolPayload_Roundtrip_PreservesParametersSchema()
    {
        var payload = BuildTool("create_reminder", ToolSchemaJson);

        var restored = Roundtrip(payload, RealtimeJsonContext.Default.RealtimeToolPayload);

        Assert.AreEqual("create_reminder", restored.Name);
        Assert.AreEqual(payload.Description, restored.Description);
        // parameters 必须是 JSON 对象而非字符串（§4），Schema 内容原样保持。
        Assert.AreEqual(JsonValueKind.Object, restored.Parameters.ValueKind);
        Assert.AreEqual(ToolSchemaJson, restored.Parameters.GetRawText());
    }

    [TestMethod]
    public void InputStatePayload_Roundtrip_PreservesEnabledFlag()
    {
        var payload = new InputStatePayload { SessionId = SessionId, Enabled = false };

        var restored = Roundtrip(payload, RealtimeJsonContext.Default.InputStatePayload);

        Assert.AreEqual(SessionId, restored.SessionId);
        Assert.IsFalse(restored.Enabled);
    }

    [TestMethod]
    public void ToolResultPayload_Roundtrip_PreservesSuccessAndFailureVariants()
    {
        // 成功：output 为 UTF-8 JSON 文本，error 省略（§4）。
        var success = new ToolResultPayload
        {
            SessionId = SessionId,
            ResponseId = ResponseId,
            CallId = "call-0001",
            Success = true,
            Output = """{"ok":true}""",
        };
        var restoredSuccess = Roundtrip(success, RealtimeJsonContext.Default.ToolResultPayload);
        Assert.AreEqual(SessionId, restoredSuccess.SessionId);
        Assert.AreEqual(ResponseId, restoredSuccess.ResponseId);
        Assert.AreEqual("call-0001", restoredSuccess.CallId);
        Assert.IsTrue(restoredSuccess.Success);
        Assert.AreEqual("""{"ok":true}""", restoredSuccess.Output);
        Assert.IsNull(restoredSuccess.Error);

        // 失败：success=false 时 error.code/message 必填（§4）。
        var failure = new ToolResultPayload
        {
            SessionId = SessionId,
            ResponseId = ResponseId,
            CallId = "call-0002",
            Success = false,
            Error = new RealtimeToolErrorPayload { Code = 3001, Message = "工具执行超时" },
        };
        var restoredFailure = Roundtrip(failure, RealtimeJsonContext.Default.ToolResultPayload);
        Assert.IsFalse(restoredFailure.Success);
        Assert.IsNull(restoredFailure.Output);
        Assert.IsNotNull(restoredFailure.Error);
        Assert.AreEqual(3001, restoredFailure.Error.Code);
        Assert.AreEqual("工具执行超时", restoredFailure.Error.Message);
    }

    [TestMethod]
    public void InterruptOutputPayload_Roundtrip_PreservesIds()
    {
        var payload = new InterruptOutputPayload { SessionId = SessionId, ResponseId = ResponseId };

        var restored = Roundtrip(payload, RealtimeJsonContext.Default.InterruptOutputPayload);

        Assert.AreEqual(SessionId, restored.SessionId);
        Assert.AreEqual(ResponseId, restored.ResponseId);
    }

    [TestMethod]
    public void SessionClosePayload_Roundtrip_PreservesReason()
    {
        var payload = new SessionClosePayload { SessionId = SessionId, Reason = "modeChanged" };

        var restored = Roundtrip(payload, RealtimeJsonContext.Default.SessionClosePayload);

        Assert.AreEqual(SessionId, restored.SessionId);
        Assert.AreEqual("modeChanged", restored.Reason);
    }

    [TestMethod]
    public void PlaybackAckPayload_Roundtrip_PreservesChunkAndPlayedMs()
    {
        // chunkCompleted：chunkId 非负、playedAudioMs 为实际播放毫秒数（§5）。
        var chunkAck = new PlaybackAckPayload
        {
            SessionId = SessionId,
            ResponseId = ResponseId,
            TurnId = TurnId,
            ChunkId = 3,
            Kind = "chunkCompleted",
            PlayedAudioMs = 120,
        };
        var restoredChunk = Roundtrip(chunkAck, RealtimeJsonContext.Default.PlaybackAckPayload);
        Assert.AreEqual(SessionId, restoredChunk.SessionId);
        Assert.AreEqual(ResponseId, restoredChunk.ResponseId);
        Assert.AreEqual(TurnId, restoredChunk.TurnId);
        Assert.AreEqual(3L, restoredChunk.ChunkId);
        Assert.AreEqual("chunkCompleted", restoredChunk.Kind);
        Assert.AreEqual(120, restoredChunk.PlayedAudioMs);

        // completed：无片段回执，chunkId=-1、playedAudioMs=0（§5）。
        var completed = new PlaybackAckPayload
        {
            SessionId = SessionId,
            ResponseId = ResponseId,
            TurnId = TurnId,
            Kind = "completed",
        };
        var restoredCompleted = Roundtrip(completed, RealtimeJsonContext.Default.PlaybackAckPayload);
        Assert.AreEqual(-1L, restoredCompleted.ChunkId);
        Assert.AreEqual(0, restoredCompleted.PlayedAudioMs);
    }

    [TestMethod]
    public void PingPayload_Roundtrip_ProducesEmptyObject()
    {
        // 0x18 实际发送用 EncodeEmpty；本类型仅为载荷体系完整性保留，序列化应为 {}。
        var json = JsonSerializer.Serialize(new PingPayload(), RealtimeJsonContext.Default.PingPayload);
        Assert.AreEqual("{}", json);

        var restored = JsonSerializer.Deserialize(json, RealtimeJsonContext.Default.PingPayload);
        Assert.IsNotNull(restored);
    }

    // ---------- 集合根往返（§8：数组根须显式登记 JsonSerializable） ----------
    [TestMethod]
    public void ToolList_RootRoundtrip_PreservesOrderAndParametersSchema()
    {
        List<RealtimeToolPayload> tools =
        [
            BuildTool("send_text", ToolSchemaJson),
            BuildTool("clear_panel", """{"type":"object","properties":{}}"""),
        ];

        var restored = Roundtrip(tools, RealtimeJsonContext.Default.ListRealtimeToolPayload);

        Assert.AreEqual(2, restored.Count);
        Assert.AreEqual("send_text", restored[0].Name);
        Assert.AreEqual(ToolSchemaJson, restored[0].Parameters.GetRawText());
        Assert.AreEqual("clear_panel", restored[1].Name);
        Assert.AreEqual(JsonValueKind.Object, restored[1].Parameters.ValueKind);
        Assert.AreEqual("""{"type":"object","properties":{}}""", restored[1].Parameters.GetRawText());
    }

    // ---------- OutputEnabled 缺省与显式值（§4） ----------
    [TestMethod]
    public void SessionOpen_OutputEnabled_DefaultsTrue_WhenOmitted()
    {
        // 缺省：JSON 不含 outputEnabled 时生效值应为默认 true（原始属性为 null）。
        const string json = $$"""{"protocolVersion":1,"sessionId":"{{SessionId}}","tools":[]}""";
        var restored = JsonSerializer.Deserialize(json, RealtimeJsonContext.Default.SessionOpenPayload);

        Assert.IsNotNull(restored);
        Assert.IsNull(restored.OutputEnabled);
        Assert.IsTrue(restored.OutputEnabledEffective);
        // 缺省时按 WhenWritingNull 省略写出（§4：缺失即默认 true）。
        var written = JsonSerializer.Serialize(
            new SessionOpenPayload { SessionId = SessionId }, RealtimeJsonContext.Default.SessionOpenPayload);
        Assert.IsFalse(written.Contains("\"outputEnabled\""), "缺省 outputEnabled 应省略写出，由接收方取默认 true");
    }

    [TestMethod]
    public void SessionOpen_OutputEnabled_ExplicitFalse_SurvivesRoundtrip()
    {
        var payload = new SessionOpenPayload { SessionId = SessionId, OutputEnabled = false };

        var json = JsonSerializer.Serialize(payload, RealtimeJsonContext.Default.SessionOpenPayload);
        StringAssert.Contains(json, "\"outputEnabled\":false");

        var restored = JsonSerializer.Deserialize(json, RealtimeJsonContext.Default.SessionOpenPayload);
        Assert.IsNotNull(restored);
        Assert.IsFalse(restored.OutputEnabled);
        Assert.IsFalse(restored.OutputEnabledEffective);
    }

    [TestMethod]
    public void SessionOpen_OutputEnabled_ExplicitNull_TakesDefaultTrue()
    {
        // §3：显式 null 不视为省略；bool? 承载下 null 的生效值仍为默认 true。
        const string json = $$"""{"protocolVersion":1,"sessionId":"{{SessionId}}","outputEnabled":null,"tools":[]}""";
        var restored = JsonSerializer.Deserialize(json, RealtimeJsonContext.Default.SessionOpenPayload);

        Assert.IsNotNull(restored);
        Assert.IsNull(restored.OutputEnabled);
        Assert.IsTrue(restored.OutputEnabledEffective);
    }

    // ---------- 小驼峰键名抽查（§3：显式 JsonPropertyName，不依赖命名策略） ----------
    [TestMethod]
    public void SessionOpen_UsesCamelCaseKeys_AndOmitsNullOptionalFields()
    {
        var json = JsonSerializer.Serialize(
            new SessionOpenPayload { SessionId = SessionId, OutputEnabled = true }, RealtimeJsonContext.Default.SessionOpenPayload);

        // 抽查小驼峰键：sessionId、outputEnabled；不得出现 PascalCase。
        StringAssert.Contains(json, "\"sessionId\":");
        StringAssert.Contains(json, "\"outputEnabled\":true");
        Assert.IsFalse(json.Contains("\"SessionId\""), "键名不应为 PascalCase：SessionId");
        Assert.IsFalse(json.Contains("\"OutputEnabled\""), "键名不应为 PascalCase：OutputEnabled");

        // WhenWritingNull：voiceId / instructions 为 null 时省略（§4）。
        Assert.IsFalse(json.Contains("\"voiceId\""), "null voiceId 应省略");
        Assert.IsFalse(json.Contains("\"instructions\""), "null instructions 应省略");
    }

    // ---------- 辅助 ----------

    /// <summary>经源生成 JsonTypeInfo 做序列化→反序列化往返，全程无运行时反射。</summary>
    private static T Roundtrip<T>(T value, JsonTypeInfo<T> typeInfo)
    {
        var json = JsonSerializer.Serialize(value, typeInfo);
        var restored = JsonSerializer.Deserialize(json, typeInfo);
        Assert.IsNotNull(restored);
        return restored;
    }

    /// <summary>构造工具描述：parameters 用 JsonDocument 解析后 Clone，脱离文档生命周期。</summary>
    private static RealtimeToolPayload BuildTool(string name, string schemaJson)
    {
        using var document = JsonDocument.Parse(schemaJson);
        return new RealtimeToolPayload
        {
            Name = name,
            Description = $"测试工具 {name}",
            Parameters = document.RootElement.Clone(),
        };
    }
}