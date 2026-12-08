namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// 本地 ID 生成与 MOSS 上游 ID 映射（05 §2）。纯逻辑、无 IO：
/// responseId 形如 <c>r00000001</c>，turnId 形如 <c>t00000001</c>（前缀 + 8 位零填充递增）；
/// MOSS 上游用 run_id / turn_id 标识一轮，这里统一映射到本地 turnId，
/// turn 所属 response 由适配层通过 <see cref="RegisterResponseForTurn"/> 维护；
/// chunkId 在所属 response 内从 0 递增。
/// 单会话内串行调用（读循环 / 上游事件循环同一线程语义），故用普通 Dictionary，不加锁。
/// </summary>
internal sealed class RealtimeIdMapper
{
    private readonly Dictionary<string, string> _runToTurn = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _upstreamTurnToTurn = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _turnToResponse = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _responseChunkSeq = new(StringComparer.Ordinal);
    private int _responseSeq;
    private int _turnSeq;

    /// <summary>生成新的本地 responseId：<c>r</c> + 8 位零填充递增序号，从 1 开始。</summary>
    public string NewResponseId() => "r" + (++_responseSeq).ToString("D8");

    /// <summary>生成新的本地 turnId：<c>t</c> + 8 位零填充递增序号，从 1 开始。</summary>
    public string NewTurnId() => "t" + (++_turnSeq).ToString("D8");

    /// <summary>
    /// 登记一轮 MOSS 上游标识：为 (runId, turnId) 分配一个本地 turnId 并建立双向反查。
    /// 同一 run_id 或 upstream turn_id 重复登记视为同一轮，返回已分配的本地 turnId（幂等）。
    /// </summary>
    /// <param name="upstreamRunId">MOSS 上游 run_id；空串表示缺失，不参与映射。</param>
    /// <param name="upstreamTurnId">MOSS 上游 turn_id；空串表示缺失，不参与映射。</param>
    /// <returns>本地 turnId；两个上游标识都为空时返回 null（无法建立映射）。</returns>
    public string? RegisterTurn(string upstreamRunId, string upstreamTurnId)
    {
        // 任一上游标识已登记过，复用同一本地 turnId，并补齐另一侧映射。
        string? existing = null;
        if (upstreamRunId.Length > 0 && _runToTurn.TryGetValue(upstreamRunId, out var byRun))
        {
            existing = byRun;
        }

        if (upstreamTurnId.Length > 0 && _upstreamTurnToTurn.TryGetValue(upstreamTurnId, out var byTurn))
        {
            existing ??= byTurn;
        }

        if (existing is null && upstreamRunId.Length == 0 && upstreamTurnId.Length == 0)
        {
            return null;
        }

        var turnId = existing ?? NewTurnId();
        if (upstreamRunId.Length > 0)
        {
            _runToTurn[upstreamRunId] = turnId;
        }

        if (upstreamTurnId.Length > 0)
        {
            _upstreamTurnToTurn[upstreamTurnId] = turnId;
        }

        return turnId;
    }

    /// <summary>
    /// 登记 turn 所属 response（MOSS 上游没有 response 概念，归属由适配层维护）。
    /// 重复登记以最后一次为准；同时为该 response 初始化 chunk 序号（已有则保留）。
    /// </summary>
    public void RegisterResponseForTurn(string turnId, string responseId)
    {
        _turnToResponse[turnId] = responseId;
        _responseChunkSeq.TryAdd(responseId, 0);
    }

    /// <summary>按 MOSS 上游 run_id 反查本地 turnId。</summary>
    public bool TryGetTurnByRun(string upstreamRunId, out string turnId)
        => _runToTurn.TryGetValue(upstreamRunId, out turnId!);

    /// <summary>按 MOSS 上游 turn_id 反查本地 turnId。</summary>
    public bool TryGetTurnByUpstreamTurn(string upstreamTurnId, out string turnId)
        => _upstreamTurnToTurn.TryGetValue(upstreamTurnId, out turnId!);

    /// <summary>按本地 turnId 反查所属 responseId。</summary>
    public bool TryGetResponse(string turnId, out string responseId)
        => _turnToResponse.TryGetValue(turnId, out responseId!);

    /// <summary>
    /// 取 response 内下一个 chunkId，从 0 递增（05 §4 音频头 chunkId 为 Int64）。
    /// 未登记的 responseId 自动从 0 开始计数。
    /// </summary>
    public long NextChunkId(string responseId)
    {
        var next = _responseChunkSeq.TryGetValue(responseId, out var current) ? current : 0;
        _responseChunkSeq[responseId] = next + 1;
        return next;
    }

    /// <summary>
    /// 规范化上游工具调用 callId：非空原样保留；缺失时生成 <c>c</c> + Guid 的 N 格式（32 位十六进制）。
    /// </summary>
    public static string NormalizeCallId(string? upstreamCallId)
        => string.IsNullOrEmpty(upstreamCallId) ? "c" + Guid.NewGuid().ToString("N") : upstreamCallId;

    /// <summary>清空全部映射与序号（会话关闭或重建时调用），之后 ID 重新从 1 / 0 计。</summary>
    public void Reset()
    {
        _runToTurn.Clear();
        _upstreamTurnToTurn.Clear();
        _turnToResponse.Clear();
        _responseChunkSeq.Clear();
        _responseSeq = 0;
        _turnSeq = 0;
    }
}