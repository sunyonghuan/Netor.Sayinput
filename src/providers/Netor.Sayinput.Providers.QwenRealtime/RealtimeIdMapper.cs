using System.Globalization;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Providers.QwenRealtime;

/// <summary>
/// 本地 ID 分配与上游 ID 双向映射（05 §2）。responseId 形如 "r" + 8 位十进制零填充，
/// turnId 形如 "t" + 同格式，均单调递增；千问上游 turn 键为
/// (response_id, item_id, content_index) 三元组，拼接字符串作映射键。
/// callId 原样保留上游值，上游缺失时以 "c" + GUID 兜底。
/// 线程模型：单会话内由事件循环串行调用，字典用普通 <see cref="Dictionary{TKey,TValue}"/>
/// 即可，无需并发容器；仅递增计数器用 Interlocked 防御跨线程误用。
/// </summary>
internal sealed class RealtimeIdMapper
{
    // 三元组分隔符用不可见控制字符，避免上游 ID 含常规分隔符时键碰撞。
    private const char KeySeparator = '\u001f';

    private readonly Dictionary<string, string> _responseToUpstream = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _upstreamToResponse = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _turnToKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _keyToTurn = new(StringComparer.Ordinal);
    private int _responseCounter;
    private int _turnCounter;

    /// <summary>当前会话 id；由外部在 <see cref="Reset"/> 时传入并校验，本类不生成。</summary>
    public string SessionId { get; private set; } = string.Empty;

    /// <summary>分配新的本地 responseId："r" + 8 位十进制零填充，单调递增。</summary>
    public string NewResponseId() =>
        "r" + Interlocked.Increment(ref _responseCounter).ToString("D8", CultureInfo.InvariantCulture);

    /// <summary>分配新的本地 turnId："t" + 8 位十进制零填充，单调递增。</summary>
    public string NewTurnId() =>
        "t" + Interlocked.Increment(ref _turnCounter).ToString("D8", CultureInfo.InvariantCulture);

    /// <summary>
    /// 登记上游 response_id 并分配本地 responseId，建立 Ordinal 双向映射。
    /// 同一上游 ID 重复登记时返回既有映射，保证事件重放幂等。
    /// </summary>
    public string RegisterResponse(string upstreamId)
    {
        ArgumentException.ThrowIfNullOrEmpty(upstreamId);
        if (_upstreamToResponse.TryGetValue(upstreamId, out var existing))
        {
            return existing;
        }

        var responseId = NewResponseId();
        _upstreamToResponse.Add(upstreamId, responseId);
        _responseToUpstream.Add(responseId, upstreamId);
        return responseId;
    }

    /// <summary>
    /// 登记上游 turn 三元组并分配本地 turnId；同一三元组重复登记返回既有映射。
    /// </summary>
    public string RegisterTurn(string upstreamResponseId, string upstreamItemId, int contentIndex)
    {
        ArgumentException.ThrowIfNullOrEmpty(upstreamResponseId);
        ArgumentException.ThrowIfNullOrEmpty(upstreamItemId);
        var key = MakeTurnKey(upstreamResponseId, upstreamItemId, contentIndex);
        if (_keyToTurn.TryGetValue(key, out var existing))
        {
            return existing;
        }

        var turnId = NewTurnId();
        _keyToTurn.Add(key, turnId);
        _turnToKey.Add(turnId, key);
        return turnId;
    }

    /// <summary>由本地 responseId 反查上游 response_id。</summary>
    public bool TryGetResponse(string responseId, out string upstreamId) =>
        _responseToUpstream.TryGetValue(responseId, out upstreamId!);

    /// <summary>由上游 response_id 正查本地 responseId（事件翻译用）。</summary>
    public bool TryGetResponseByUpstream(string upstreamId, out string responseId) =>
        _upstreamToResponse.TryGetValue(upstreamId, out responseId!);

    /// <summary>由本地 turnId 反查上游三元组键（分隔符拼接，可拆回三段）。</summary>
    public bool TryGetTurn(string turnId, out string turnKey) =>
        _turnToKey.TryGetValue(turnId, out turnKey!);

    /// <summary>由上游三元组正查本地 turnId（事件翻译用）。</summary>
    public bool TryGetTurnByUpstream(string upstreamResponseId, string upstreamItemId, int contentIndex, out string turnId) =>
        _keyToTurn.TryGetValue(MakeTurnKey(upstreamResponseId, upstreamItemId, contentIndex), out turnId!);

    /// <summary>callId 原样保留：上游有值用上游，缺失时 "c" + 32 位十六进制 GUID 兜底。</summary>
    public static string ResolveCallId(string? upstreamCallId) =>
        string.IsNullOrEmpty(upstreamCallId) ? "c" + Guid.NewGuid().ToString("N") : upstreamCallId;

    /// <summary>
    /// 新会话开始时清空全部映射与计数器。sessionId 由外部传入，本方法只校验格式
    /// （32 字节小写十六进制 ASCII，05 §2），不生成；校验失败抛异常，不清空既有状态。
    /// </summary>
    public void Reset(string sessionId)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        if (sessionId.Length != RealtimeFrameType.SessionIdLength || !IsLowerHex(sessionId))
        {
            throw new ArgumentException("sessionId 必须为 32 位小写十六进制字符。", nameof(sessionId));
        }

        _responseToUpstream.Clear();
        _upstreamToResponse.Clear();
        _turnToKey.Clear();
        _keyToTurn.Clear();
        Interlocked.Exchange(ref _responseCounter, 0);
        Interlocked.Exchange(ref _turnCounter, 0);
        SessionId = sessionId;
    }

    private static string MakeTurnKey(string upstreamResponseId, string upstreamItemId, int contentIndex) =>
        string.Concat(upstreamResponseId, KeySeparator.ToString(), upstreamItemId,
            KeySeparator.ToString(), contentIndex.ToString(CultureInfo.InvariantCulture));

    private static bool IsLowerHex(string value)
    {
        foreach (var c in value)
        {
            if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
            {
                return false;
            }
        }

        return true;
    }
}