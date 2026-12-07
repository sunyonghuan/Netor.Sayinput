using System.Collections.Concurrent;
using System.Text;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具调度器：包装 <see cref="AiToolRegistry"/>，对模型发起的工具调用施加
/// 会话门控、按 CallId 去重、超时与取消控制，并把 <see cref="AssistantToolCall"/>
/// 映射为 <see cref="AiToolCallContext"/> 后执行工具。
/// </summary>
/// <remarks>
/// 线程安全：可被并发调用（工具事件来自会话循环）。活动会话凭据用 volatile 字段承载，
/// 去重缓存用 <see cref="ConcurrentDictionary{TKey,TValue}"/>（Ordinal）+
/// 每 CallId 一个 <see cref="Lazy{T}"/>（ExecutionAndPublication）保证同 CallId 只执行一次；
/// 执行中的重复 CallId 等待同一 Task。会话切换与去重缓存清空之间存在极小并发窗口
/// （旧会话的在途调用可能短暂写入新缓存），该窗口按设计裁定可接受：
/// 会话门控保证过期会话的调用被拒绝，迟到结果由上层按 SessionId 丢弃。
/// 全部路径异步等待，不阻塞调用方线程；不使用反射。
/// </remarks>
public sealed class AiToolDispatcher
{
    private readonly AiToolRegistry _registry;
    private readonly TimeSpan _toolTimeout;
    private readonly ConcurrentDictionary<string, Lazy<Task<AiToolResult>>> _pending =
        new(StringComparer.Ordinal);

    private volatile string? _activeSessionId;

    /// <summary>
    /// 构造调度器。
    /// </summary>
    /// <param name="registry">工具注册表。</param>
    /// <param name="toolTimeout">单次工具执行的超时上限；null 时默认 30 秒。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="toolTimeout"/> 小于等于零时抛出。</exception>
    public AiToolDispatcher(AiToolRegistry registry, TimeSpan? toolTimeout = null)
    {
        _registry = registry;
        _toolTimeout = toolTimeout ?? TimeSpan.FromSeconds(30);
        if (_toolTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(toolTimeout), "工具超时上限必须大于零。");
        }
    }

    /// <summary>
    /// 激活会话：切换活动凭据并清空去重缓存，旧会话的 CallId 不再命中新会话。
    /// 同凭据重复调用幂等，不清缓存。
    /// </summary>
    /// <param name="sessionId">会话代次凭据，不得为空白。</param>
    /// <exception cref="ArgumentException"><paramref name="sessionId"/> 为 null 或空白时抛出。</exception>
    public void ActivateSession(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        if (string.Equals(_activeSessionId, sessionId, StringComparison.Ordinal))
        {
            return;
        }

        // 先换凭据再清缓存：窗口内旧会话调用被门控拒绝，新会话调用最多重复执行一次
        // 而被清空前的缓存条目覆盖；并发窗口按 remarks 所述可接受。
        _activeSessionId = sessionId;
        _pending.Clear();
    }

    /// <summary>
    /// 停用会话：仅当前活动凭据与 <paramref name="sessionId"/> 相等（Ordinal）时
    /// 置空并清空去重缓存；否则无操作（幂等）。
    /// </summary>
    /// <param name="sessionId">要停用的会话凭据。</param>
    public void DeactivateSession(string sessionId)
    {
        if (!string.Equals(_activeSessionId, sessionId, StringComparison.Ordinal))
        {
            return;
        }

        _activeSessionId = null;
        _pending.Clear();
    }

    /// <summary>
    /// 调度一次工具调用：会话门控 → 按 CallId 去重 → 查注册表 → 带超时执行。
    /// 失败以结构化 <see cref="AiToolResult"/> 返回，不向调用方抛业务异常。
    /// </summary>
    /// <param name="call">模型发起的工具调用请求。</param>
    /// <param name="cancellationToken">外部取消令牌；触发时返回 <see cref="AiToolErrorKind.Cancelled"/>。</param>
    /// <returns>工具执行结果；同活动会话内重复 CallId 回送首次结果（含失败）。</returns>
    public async ValueTask<AiToolResult> DispatchAsync(AssistantToolCall call, CancellationToken cancellationToken)
    {
        var active = _activeSessionId;
        if (active is null || !string.Equals(active, call.SessionId, StringComparison.Ordinal))
        {
            // 过期会话不缓存不执行；返回失败结果供上层丢弃，迟到结果不得回送。
            return AiToolResult.Fail(
                AiToolErrorKind.StaleSession,
                $"过期会话或无活动会话，工具调用未执行：SessionId={call.SessionId}，CallId={call.CallId}。");
        }

        // Lazy 默认 ExecutionAndPublication：并发同 CallId 只构造并启动一次执行；
        // 未知工具等失败结果同样缓存，保证同 CallId 幂等。缓存任务绑定首个调用方的
        // cancellationToken，后续重复调用等待同一 Task（去重语义优先于各自取消）。
        var lazy = _pending.GetOrAdd(
            call.CallId,
            _ => new Lazy<Task<AiToolResult>>(() => ExecuteCoreAsync(call, cancellationToken)));
        return await lazy.Value.ConfigureAwait(false);
    }

    /// <summary>
    /// 实际执行：查注册表、建链接取消源施加超时、构造上下文并调用工具。
    /// </summary>
    private async Task<AiToolResult> ExecuteCoreAsync(AssistantToolCall call, CancellationToken cancellationToken)
    {
        if (!_registry.TryGet(call.Name, out var tool))
        {
            return AiToolResult.Fail(AiToolErrorKind.UnknownTool, $"注册表中无此工具：{call.Name}。");
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(_toolTimeout);
        var context = new AiToolCallContext(call.SessionId, call.ResponseId, call.CallId);
        try
        {
            // 正常返回原样透传（含工具自身返回的失败结果）。
            return await tool.InvokeAsync(context, Encoding.UTF8.GetBytes(call.ArgumentsJson), linked.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return AiToolResult.Fail(
                    AiToolErrorKind.Cancelled,
                    $"工具调用已取消：{call.Name}，CallId={call.CallId}。");
            }

            // 外部未取消而链接令牌触发 → 超时；有副作用调用禁止自动重试。
            // 超时后底层任务若迟到完成，其结果不再被等待，自然丢弃不回送。
            return AiToolResult.Fail(
                AiToolErrorKind.TimedOut,
                $"工具 {call.Name} 执行超过 {_toolTimeout.TotalSeconds:0.##} 秒超时上限，已放弃等待；不自动重试。");
        }
        catch (Exception ex)
        {
            // 防御兜底：适配器正常已把异常转 ExecutionFailed，此处覆盖绕过适配器的实现。
            return AiToolResult.Fail(
                AiToolErrorKind.ExecutionFailed,
                $"工具 {call.Name} 执行异常：{ex.Message}");
        }
        // using 声明在方法退出时 Dispose 链接 CTS，注销 CancelAfter 计时器。
    }
}