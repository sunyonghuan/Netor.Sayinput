using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 向语音供应商适配子进程推送音频、接收文本（03 §4–§6）。**不含 requestId**（02 §9 D3）。
/// 实现负责子进程生命周期与背压，调用方只关心事件流。
/// </summary>
public interface ISpeechStreamClient : IAsyncDisposable
{
    /// <summary>当前子进程状态；未启动为 <see cref="ProcessState.Stopped"/>。</summary>
    ProcessState State { get; }

    /// <summary>最近一次状态说明，用于设置页与面板提示；无则为 null。</summary>
    string? StatusMessage { get; }

    /// <summary>
    /// 启动子进程并等待 <c>ProcessState(ready)</c>。可重复调用，已就绪立即返回。
    /// </summary>
    /// <exception cref="SpeechStreamStartException">启动失败或超时。</exception>
    Task StartAsync(ProviderDescriptor provider, CancellationToken cancellationToken);

    /// <summary>结束当前会话并等待子进程回 <c>Closed</c>；无活动会话时立即返回。</summary>
    Task StopAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 开启一次会话：发送 <c>SessionStart</c>，返回下行事件流直到 <c>Closed</c>。
    /// 上行音频通过 <paramref name="audio"/> 推入，流结束即发送 <c>SessionEnd</c>。
    /// </summary>
    IAsyncEnumerable<SpeechStreamEvent> StreamAsync(
        SpeechSessionOptions options,
        IAsyncEnumerable<ReadOnlyMemory<byte>> audio,
        CancellationToken cancellationToken);
}

/// <summary>子进程状态（03 §5.1 的 <c>ProcessState</c> + 主进程侧生命周期）。</summary>
public enum ProcessState
{
    /// <summary>未启动。</summary>
    Stopped = 0,

    /// <summary>已拉起，等待 <c>ready</c>。</summary>
    Warming = 1,

    /// <summary>可接受会话。</summary>
    Ready = 2,

    /// <summary>子进程报告不可用（配置缺失、依赖未安装）。</summary>
    Unavailable = 3,

    /// <summary>崩溃或协议错误后进入退避重启。</summary>
    Restarting = 4,

    /// <summary>连续重启超限，当前不可用。</summary>
    Failed = 5,
}

/// <summary>会话启动参数（03 §5.2）。</summary>
public sealed record SpeechSessionOptions
{
    /// <summary>16 位小写十六进制；缺省由实现生成。</summary>
    public string? SessionId { get; init; }

    public string? Language { get; init; }

    public IReadOnlyList<string>? Hotwords { get; init; }

    public string? Persona { get; init; }

    /// <summary>
    /// 主进程配置里的语言标识映射到供应商协议值。
    /// <para>
    /// <c>Auto</c> 必须映射成 <c>auto</c> 并原样下传：供应商用它表示「不提示语种」
    /// （qianwen 的 <c>HasLanguageHint</c> 就靠这个语义决定上不上送 language 字段）。
    /// 把未知值原样转小写而不是默认成 <c>zh</c>：写死中文会让设置里的语言选择变成假开关。
    /// </para>
    /// </summary>
    public static string NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return "zh";
        }

        var trimmed = language.Trim();
        if (trimmed.Equals("Chinese", StringComparison.OrdinalIgnoreCase))
        {
            return "zh";
        }

        if (trimmed.Equals("English", StringComparison.OrdinalIgnoreCase))
        {
            return "en";
        }

        return trimmed.Equals("Auto", StringComparison.OrdinalIgnoreCase)
            ? "auto"
            : trimmed.ToLowerInvariant();
    }
}

/// <summary>下行事件（03 §5）。<c>Pong</c> 与 <c>ProcessState</c> 由客户端内部消化，不进事件流。</summary>
public abstract record SpeechStreamEvent
{
    /// <summary>增量或快照文本，语义见 <see cref="PartialMode"/>。</summary>
    public sealed record Partial(int SegmentId, int Seq, string Text) : SpeechStreamEvent;

    /// <summary>该段完整终稿，须覆盖此前全部 <see cref="Partial"/>。</summary>
    public sealed record Final(int SegmentId, int Seq, string Text, double? Confidence) : SpeechStreamEvent;

    /// <summary>会话失败。<c>Closed</c> 随后到达（或由客户端补齐）。</summary>
    public sealed record Failed(int Code, string Message, bool Recoverable) : SpeechStreamEvent;

    /// <summary>会话终态，事件流到此结束。</summary>
    public sealed record Closed(string Reason, int AudioChunks, int AudioDropped) : SpeechStreamEvent;
}

/// <summary>子进程启动失败：入口缺失、退避耗尽、状态不可用等。</summary>
public sealed class SpeechStreamStartException : Exception
{
    public SpeechStreamStartException(string message) : base(message)
    {
    }

    public SpeechStreamStartException(string message, Exception inner) : base(message, inner)
    {
    }
}
