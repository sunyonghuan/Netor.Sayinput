namespace Netor.Sayinput.Domain.Models;

/// <summary>
/// 一段话还没说完时的未定稿文本（04 §4.2.2）。
/// <para>
/// <see cref="Commit"/> 是本次会话内已经收到终稿的前缀，<see cref="Draft"/> 是当前段的
/// <b>覆盖式</b>快照：同段后到的快照必须整条替换，不能与上一条拼接。
/// </para>
/// <para>
/// 它不是结果：命令词匹配、发送、回填、整理、置信度过滤一律只读终稿（03 §9）。
/// </para>
/// </summary>
public sealed record TranscriptionPreview
{
    /// <summary>空预览。用于「本段没有任何未定稿文本」。</summary>
    public static readonly TranscriptionPreview None = new();

    /// <summary>本次会话内已到终稿的文本拼接，可能为空。</summary>
    public string Commit { get; init; } = string.Empty;

    /// <summary>当前段的覆盖式快照，可能为空。</summary>
    public string Draft { get; init; } = string.Empty;

    /// <summary>当前段号；无段时保持 <c>-1</c>。</summary>
    public int SegmentId { get; init; } = -1;

    /// <summary>可直接上屏的文本：已定稿前缀 + 当前草稿。</summary>
    public string Text => string.Concat(Commit, Draft);

    public bool IsEmpty => Commit.Length == 0 && Draft.Length == 0;
}
