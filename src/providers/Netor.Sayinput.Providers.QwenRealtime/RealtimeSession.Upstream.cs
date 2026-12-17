using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Providers.QwenRealtime;

/// <summary>
/// 上游接线与收尾分部（a-2c4）：ToolResult 回送、上游断连收尾、上游关闭、发送兜底与配置加载。
/// </summary>
internal sealed partial class RealtimeSession
{
    /// <summary>serve 配置快照：只存内存，不落日志、不进 ProcessState.message（05 §3）。</summary>
    private sealed record ProviderConfig(
        string? Endpoint,
        string? ApiKey,
        string? Model,
        string? VoiceId,
        string? Instructions);

    /// <summary>
    /// 0x13 ToolResult（05 §4、§5）：Open 态有上游时即发即弃回送 conversation.item.create；
    /// output 非空原样透传，否则以 error.code / message 合成失败 JSON 文本。
    /// 非 Open 态或无上游只记 stderr 丢弃，不回帧。
    /// </summary>
    private async Task<int> OnToolResultAsync(byte[] payload)
    {
        if (!TryParse(payload, RealtimeJsonContext.Default.ToolResultPayload, out ToolResultPayload? result))
        {
            return await FailAsync("ToolResult 载荷不是合法 JSON").ConfigureAwait(false);
        }

        if (_state == SessionState.Open && _client is not null)
        {
            string outputJson;
            if (!string.IsNullOrEmpty(result.Output))
            {
                outputJson = result.Output;
            }
            else
            {
                // 失败结果：BCL Utf8JsonWriter 合成 {"code":..,"message":..}，不反射（AOT）。
                var buffer = new System.Buffers.ArrayBufferWriter<byte>();
                using (var json = new Utf8JsonWriter(buffer))
                {
                    json.WriteStartObject();
                    json.WriteNumber("code", result.Error?.Code ?? 0);
                    json.WriteString("message", result.Error?.Message ?? "unknown");
                    json.WriteEndObject();
                }

                outputJson = Encoding.UTF8.GetString(buffer.WrittenSpan);
            }

            _ = SafeSendAsync(_client.SendToolOutputAsync(result.CallId, outputJson, CancellationToken.None));
        }
        else
        {
            await Console.Error.WriteLineAsync("ToolResult 丢弃：会话未开启或无上游").ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>
    /// 上游断连收尾（a-2c4）：仅 Open 态处理（迟到断连不重复发 Closed）；
    /// stderr 记脱敏原因 → Failed(2003, 可恢复) → Closed(failed, 携丢弃计数) → 计数清零回 Ready → 停播释放设备 → 关上游。
    /// 全程 CancellationToken.None；管道已关的 IOException / ObjectDisposedException 吞掉。
    /// </summary>
    private async Task OnUpstreamDisconnectedAsync(string reason)
    {
        if (_state != SessionState.Open)
        {
            return; // 迟到断连：会话已关闭或从未开启，不重复发 Closed。
        }

        try
        {
            await Console.Error.WriteLineAsync("上游断连: " + reason).ConfigureAwait(false);
            await _writer.WriteJsonAsync(RealtimeFrameType.Failed, new FailedPayload
            {
                SessionId = _sessionId, Code = 2003, Message = "上游连接断开", Recoverable = true,
            }, RealtimeJsonContext.Default.FailedPayload, CancellationToken.None).ConfigureAwait(false);
            await _writer.WriteJsonAsync(RealtimeFrameType.Closed, new ClosedPayload
            {
                SessionId = _sessionId,
                Reason = "failed",
                InputDropped = _inputDropped,
                OutputDropped = TotalOutputDropped,
            }, RealtimeJsonContext.Default.ClosedPayload, CancellationToken.None).ConfigureAwait(false);
            _inputDropped = 0;
            _outputDropped = 0;
            _state = SessionState.Ready;
            await StopPlaybackAsync().ConfigureAwait(false); // 7b：断连停播释放设备。
            await CloseUpstreamAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // 主程序已关管道：无法回帧，静默收尾。
            _ = ex;
        }
    }

    /// <summary>循环 ReadAsync 填满缓冲，返回实际读到的字节数；0 表示干净 EOF。</summary>
    private static async Task<int> FillAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[total..], ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    /// <summary>即发即弃上行发送兜底：异常只落 stderr，不崩读循环（失败计数细化留 b 批）。</summary>
    private static async Task SafeSendAsync(Task send)
    {
        try { await send.ConfigureAwait(false); }
        catch (Exception ex) { await Console.Error.WriteLineAsync("上行发送失败: " + ex.Message).ConfigureAwait(false); }
    }

    /// <summary>关闭并释放上游连接（SessionClose / EOF / 建连失败收尾共用）；异常吞掉，幂等。</summary>
    private async Task CloseUpstreamAsync()
    {
        // 收尾先清上行合块缓冲：未满块残余不得在关闭时补发，也不得跨会话残留。
        ClearUplinkBuffer();

        if (_client is null)
        {
            return;
        }

        try { await _client.CloseAsync().ConfigureAwait(false); await _client.DisposeAsync().ConfigureAwait(false); }
        catch { /* 收尾路径：已断开。 */ }

        _client = null;
    }

    /// <summary>协议错误统一出口：stderr 写原因（不含配置值），返回退出码 3。</summary>
    private static async Task<int> FailAsync(string reason)
    {
        await Console.Error.WriteLineAsync("协议错误: " + reason).ConfigureAwait(false);
        return 3;
    }

    /// <summary>源生成反序列化（05 §8，AOT）；JSON 非法或结果为 null 均返回 false。</summary>
    private static bool TryParse<T>(byte[] payload, JsonTypeInfo<T> typeInfo, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out T? value) where T : class
    {
        try
        {
            value = JsonSerializer.Deserialize(payload, typeInfo);
            return value is not null;
        }
        catch (JsonException)
        {
            value = null;
            return false;
        }
    }

    /// <summary>sessionId 必须为 32 位小写十六进制（05 §2）。</summary>
    private static bool IsValidSessionId(string sessionId)
    {
        if (sessionId.Length != RealtimeFrameType.SessionIdLength)
        {
            return false;
        }

        foreach (var c in sessionId)
        {
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 用 JsonDocument 读 endpoint / apiKey / model / voiceId / instructions 存本地 record；
    /// 文件不存在、不可读或 JSON 损坏返回 null（调用方发 unavailable 退 3）。异常细节不落日志。
    /// </summary>
    private static async Task<ProviderConfig?> LoadConfigAsync(string path, CancellationToken ct)
    {
        try
        {
            var json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var root = doc.RootElement;
            return new ProviderConfig(
                ReadString(root, "endpoint"),
                ReadString(root, "apiKey"),
                ReadString(root, "model"),
                ReadString(root, "voiceId"),
                ReadString(root, "instructions"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>读可选字符串属性：缺失或非字符串一律 null，不抛异常。</summary>
    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
