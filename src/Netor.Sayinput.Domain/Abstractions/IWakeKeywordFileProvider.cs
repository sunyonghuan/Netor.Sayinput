namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 唤醒词关键词文件生成器。把 wake.words 转成 KWS 可加载的关键词文件（04 §2.2.1）。
/// 只负责文件，不创建唤醒词检测器。
/// </summary>
public interface IWakeKeywordFileProvider
{
    /// <summary>
    /// 确保关键词文件可用。缓存命中且文件非空时不重写。
    /// <see cref="WakeKeywordFileResult.Path"/> 为 null 时调用方不得启动 KWS。
    /// </summary>
    Task<WakeKeywordFileResult> EnsureAsync(CancellationToken ct);
}

/// <summary>关键词文件生成结果。Path 为 null 表示没有可加载文件，KWS 不应启动。</summary>
public sealed record WakeKeywordFileResult(
    string? Path,
    IReadOnlyList<string> UsableWords,
    IReadOnlyList<WakeKeywordSkipped> Skipped);

/// <summary>被跳过的唤醒词与原因，用于设置页提示与日志。</summary>
public sealed record WakeKeywordSkipped(string Word, WakeKeywordSkipReason Reason);

/// <summary>唤醒词被整词跳过的原因。不部分输出音素。</summary>
public enum WakeKeywordSkipReason
{
    Empty,
    TooLong,
    NoPronunciation,
    MissingToken,
    OverLimit,
}
