using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>整理、提词与提醒解析共用的文本引擎（04 §2.1）。</summary>
public interface IPolishEngine
{
    /// <summary>引擎已就绪。未就绪时不得为了本属性去加载模型。</summary>
    bool IsAvailable { get; }

    /// <summary>按人格整理文本。空输入或超短输入直接返回原文。</summary>
    Task<PolishResult> PolishAsync(string text, PolishMode mode, CancellationToken ct);

    /// <summary>纯文本对话，用于屏幕提词。引擎未就绪时返回空串，不得拉起模型。</summary>
    Task<string> ExtractAsync(string text, string systemPrompt, int maxTokens, CancellationToken ct);

    /// <summary>提醒解析：整串消息进，出 JSON 文本。</summary>
    Task<string> ReminderChatAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct);
}

/// <summary>一条对话消息。角色使用调用方给定的原文，例如 system、user。</summary>
public sealed record ChatMessage(string Role, string Content);
