using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>CLI 一次性命令的执行结果（05 §6.3–§6.5）。</summary>
public sealed record ProviderCommandResult
{
    public required bool Ok { get; init; }

    public required int ExitCode { get; init; }

    /// <summary>面向用户的一句话；失败时是原因。</summary>
    public required string Message { get; init; }

    /// <summary><c>data</c> 的扁平化键值，供结果区列表展示；无则为空。</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Data { get; init; } = [];

    public bool TimedOut { get; init; }

    public int? LastProgress { get; init; }

    /// <summary>
    /// <c>data.choices</c> 的解析结果（05 §6.3 末段）。命令为 <c>fields[].choices.command</c>
    /// 时，每项变成下拉候选；其余命令恒为空。
    /// </summary>
    public IReadOnlyList<ProviderEnumOption> Choices { get; init; } = [];
}

/// <summary>
/// 调用供应商子进程的一次性命令（05 §6.2）。实现负责进程启动、超时与输出解析；
/// 调用方只按 <see cref="ProviderCommand"/> 声明填参数。
/// </summary>
public interface IProviderCliRunner
{
    /// <summary>
    /// 执行 <c>&lt;entry&gt; &lt;command&gt; --config &lt;abs&gt; [--key value]</c>。
    /// 超时按 <see cref="ProviderCommand.TimeoutMs"/> 终止整棵进程树且不重试。
    /// </summary>
    Task<ProviderCommandResult> RunAsync(
        ProviderDescriptor provider,
        ProviderCommand command,
        IReadOnlyDictionary<string, string>? arguments = null,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default);
}
