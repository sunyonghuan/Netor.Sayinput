using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>整理、提词与提醒解析共用的文本引擎（04 §2.1）。</summary>
public interface IPolishEngine
{
    bool IsAvailable { get; }

    /// <summary>
    /// 加载本引擎需要的资源。可重复调用，已就绪则立即返回，并发调用合并为一次。
    /// <para>
    /// 必须与 <see cref="IAsrEngine.WarmupAsync"/> 分开调用：转写走线上或供应商时，
    /// <see cref="IAsrEngine"/> 的预热完全不会碰本地宿主；整理若指望那一次预热，
    /// 本地整理就永远拿不到已加载的模型，只能一直报「整理失败」。
    /// </para>
    /// <para>线上实现是空操作：线上没有「引擎预热」这一层概念。</para>
    /// </summary>
    /// <exception cref="AsrLoadException">加载失败。</exception>
    Task WarmupAsync(CancellationToken ct);

    /// <summary>按人格整理文本。空输入或超短输入直接返回原文。</summary>
    Task<PolishResult> PolishAsync(string text, PolishMode mode, CancellationToken ct);

    /// <summary>纯文本对话，用于屏幕提词。引擎未就绪时返回空串，不得拉起模型。</summary>
    Task<string> ExtractAsync(string text, string systemPrompt, int maxTokens, CancellationToken ct);

    /// <summary>提醒解析：整串消息进，出 JSON 文本。</summary>
    Task<string> ReminderChatAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct);
}

/// <summary>一条对话消息。角色使用调用方给定的原文，例如 system、user。</summary>
public sealed record ChatMessage(string Role, string Content);
