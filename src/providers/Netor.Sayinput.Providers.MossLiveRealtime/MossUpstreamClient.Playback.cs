using System.Text.Json;

namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// <see cref="MossUpstreamClient"/> 播放回执分部（8b-ack-C）：按实际播放进度向上游发送
/// <c>playback.chunk.completed</c> / <c>playback.completed</c> / <c>playback.stopped</c>。
/// 字段 schema 依据策划 02 §1c-1（官方接口参考页与场景页交叉核对）：回执均为顶层字段，
/// 动词键是 <c>action</c>（经 SendJsonAsync 的 verbKey 参数），run_id / turn_id / chunk_id
/// 原样回传 <c>response.audio.context</c> 所携上游值，不用本地映射 ID。
/// 发送失败吞异常落 stderr，不崩接收 / 播放循环（定稿 06 第 4 条）。
/// </summary>
internal sealed partial class MossUpstreamClient
{
    /// <summary>
    /// 回执：一个上游 chunk 的音频已实际完整播放（含重采样残余）。
    /// 依据策划 02 §1c-1：<c>{"action":"playback.chunk.completed","run_id":...,"turn_id":...,"chunk_id":"..."}</c>；
    /// chunk_id 用 WriteString 发字符串形态：真实 response.audio.context 返回 chunk_id 为字符串（"1"…"80"），
    /// 数字形态被上游判 invalid_public_request，故与 context 形态保持一致。
    /// </summary>
    /// <param name="runId">上游原始 run_id（response.audio.context 所携值）。</param>
    /// <param name="turnId">上游原始 turn_id。</param>
    /// <param name="chunkId">上游原始 chunk_id。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task SendPlaybackChunkCompletedAsync(string runId, string turnId, long chunkId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(runId);
        ArgumentException.ThrowIfNullOrEmpty(turnId);
        await SendSwallowAsync("playback.chunk.completed", writer =>
        {
            writer.WriteString("run_id", runId);
            writer.WriteString("turn_id", turnId);
            writer.WriteString("chunk_id", chunkId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 回执：已收到 <c>response.audio.done</c> 且该回复音频全部实际播完。
    /// 依据策划 02 §1c-1：<c>{"action":"playback.completed","run_id":...,"turn_id":...}</c>。
    /// </summary>
    /// <param name="runId">上游原始 run_id。</param>
    /// <param name="turnId">上游原始 turn_id。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task SendPlaybackCompletedAsync(string runId, string turnId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(runId);
        ArgumentException.ThrowIfNullOrEmpty(turnId);
        await SendSwallowAsync("playback.completed", writer =>
        {
            writer.WriteString("run_id", runId);
            writer.WriteString("turn_id", turnId);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 回执：停止播放后回报实际进度。依据策划 02 §1c-1：
    /// <c>{"action":"playback.stopped","run_id":...,"turn_id":...,"played_audio_ms":&lt;int64&gt;,"reason":...}</c>；
    /// played_audio_ms 只算当前未完成队首片段已播毫秒数（整数），未开始为 0，不含已确认片段与未播队列。
    /// </summary>
    /// <param name="runId">上游原始 run_id。</param>
    /// <param name="turnId">上游原始 turn_id。</param>
    /// <param name="playedAudioMs">队首未完成片段已播毫秒数。</param>
    /// <param name="reason">停止原因（应用填写，如 upstreamInterrupted / explicitCancel）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task SendPlaybackStoppedAsync(string runId, string turnId, long playedAudioMs, string reason, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(runId);
        ArgumentException.ThrowIfNullOrEmpty(turnId);
        ArgumentException.ThrowIfNullOrEmpty(reason);
        await SendSwallowAsync("playback.stopped", writer =>
        {
            writer.WriteString("run_id", runId);
            writer.WriteString("turn_id", turnId);
            writer.WriteNumber("played_audio_ms", playedAudioMs);
            writer.WriteString("reason", reason);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>经 SendJsonAsync（verbKey: "action"）发送回执；失败只落 stderr 警告，不回抛接收 / 播放循环。</summary>
    private async Task SendSwallowAsync(string action, Action<Utf8JsonWriter> writeBody, CancellationToken cancellationToken)
    {
        try
        {
            await SendJsonAsync(action, writeBody, cancellationToken, verbKey: "action").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // 回执失败不崩循环（定稿 06 第 4 条）；只记事件名与异常类型，不落可能含敏感内容的报文。
            Console.Error.WriteLine($"[MossLiveRealtime] 播放回执发送失败（{action}）：{ex.GetType().Name}");
        }
    }
}