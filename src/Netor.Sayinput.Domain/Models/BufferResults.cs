namespace Netor.Sayinput.Domain.Models;

/// <summary>一次整理尝试。Stale 表示编辑中跳过，或返回时快照已失效。</summary>
public sealed record PolishAttempt(
    bool Succeeded,
    string Text,
    double? Confidence,
    bool Stale);

/// <summary>整理并取出最终文本。Sent 由注入侧填写，缓冲本身不表示已经回填。</summary>
public sealed record FlushResult(
    bool HasContent,
    bool Sent,
    string Text,
    double? Confidence,
    bool LowConfidence);

/// <summary>回退弹出的一句。</summary>
public sealed record UndoResult(string RemovedText, int CharacterCount);
