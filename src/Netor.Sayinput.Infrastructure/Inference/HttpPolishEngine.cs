using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>HTTP 降级整理。短输入与长度守卫在进模型前后生效，提词在未就绪时不拉起模型。</summary>
public sealed class HttpPolishEngine : IPolishEngine, IAsyncDisposable
{
    private readonly LlamaHttpSession _session;
    private readonly PolishOptions _polish;
    internal HttpPolishEngine(LlamaHttpSession session, PolishOptions polish)
    {
        _session = session;
        _polish = polish;
    }

    public bool IsAvailable => _session.State == EngineState.Ready;

    /// <summary>
    /// 建立外部服务会话。转写走供应商时 HTTP 会话不会因转写预热而被拉起，
    /// 整理必须自己把它叫起来，否则 <see cref="PolishAsync"/> 永远在未就绪上失败。
    /// </summary>
    public Task WarmupAsync(CancellationToken ct) => _session.LoadAsync(ct);


    public async Task<PolishResult> PolishAsync(string text, PolishMode mode, CancellationToken ct)
    {
        var original = text ?? string.Empty;
        if (PolishGuard.ShouldSkipModel(original))
        {
            return PolishResponses.Original(original, mode);
        }

        // 兜底：用户关掉「启动预热」时共享会话一直未起，以前这里会直接撞上
        // CompleteAsync 的「推理引擎未就绪」，表现为整理永远失败且看不出原因。
        // 与 InProcessPolishEngine 保持同一行为：整理是用户显式动作，按需加载一次。
        if (!IsAvailable)
        {
            await _session.LoadAsync(ct).ConfigureAwait(false);
        }

        var system = await _session.Prompts.LoadAsync(mode, ct).ConfigureAwait(false);
        var json = LlamaChatJson.WriteText(system, original, _session.Loras.For(InferencePurpose.Polish), maxTokens: null);
        var completed = await _session.CompleteAsync(json, ct).ConfigureAwait(false);
        return PolishResponses.FromModel(original, completed.Text, mode, completed.Confidence, completed.ElapsedMs, _polish);
    }

    public async Task<string> ExtractAsync(string text, string systemPrompt, int maxTokens, CancellationToken ct)
    {
        if (!IsAvailable)
        {
            return string.Empty;
        }

        var json = LlamaChatJson.WriteText(
            systemPrompt ?? string.Empty,
            text ?? string.Empty,
            ExtractScales(),
            maxTokens);
        var completed = await _session.CompleteAsync(json, ct).ConfigureAwait(false);
        return completed.Text.Trim();
    }

    public async Task<string> ReminderChatAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var json = LlamaChatJson.WriteMessages(messages, _session.Loras.For(InferencePurpose.Reminder));
        var completed = await _session.CompleteAsync(json, ct).ConfigureAwait(false);
        return completed.Text.Trim();
    }

    public ValueTask DisposeAsync() => _session.DisposeAsync();

    private IReadOnlyList<LoraScale> ExtractScales()
    {
        if (_session.Loras.ExtractId is not null)
        {
            return _session.Loras.For(InferencePurpose.Extract);
        }

        if (_session.Loras.PolishId is not null)
        {
            return _session.Loras.For(InferencePurpose.Polish);
        }

        throw new AsrInferenceException("没有可用的整理 LoRA，提词无法离开 ASR 模式。");
    }
}
