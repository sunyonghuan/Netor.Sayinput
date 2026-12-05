using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>
/// 进程内整理外壳。与转写共用调用方传入的同一个 <see cref="IInferenceHost"/>。
/// 提词在宿主未就绪时返回空串且不拉起模型；整理作为用户显式动作，允许按需加载一次。
/// </summary>
public sealed class InProcessPolishEngine : IPolishEngine
{
    private readonly IInferenceHost _host;
    private readonly PolishOptions _polish;
    private readonly PolishPromptCatalog _prompts;

    public InProcessPolishEngine(IInferenceHost host, PolishOptions polish, PathResolver paths, ILogger logger)
    {
        _host = host;
        _polish = polish;
        _prompts = new PolishPromptCatalog(LoraMountPlan.ResolveDirectory(paths, polish.LoraDir), logger);
    }

    public bool IsAvailable => _host.State == EngineState.Ready;

    /// <summary>
    /// 加载共享宿主。转写走线上或供应商时没有任何人会调用宿主的 LoadAsync，
    /// 这里就是本地整理唯一的预热入口；宿主已就绪时 LoadAsync 立即返回，不会重复加载。
    /// </summary>
    public Task WarmupAsync(CancellationToken ct) => _host.LoadAsync(ct);

    public async Task<PolishResult> PolishAsync(string text, PolishMode mode, CancellationToken ct)
    {
        var original = text ?? string.Empty;
        if (PolishGuard.ShouldSkipModel(original))
        {
            return PolishResponses.Original(original, mode);
        }

        // 兜底：用户关掉「启动预热」时宿主一直未加载，以前这里会直接抛「进程内模型还没加载」，
        // 表现为整理永久失败。整理是用户显式动作，按需加载一次比报一个无法自救的错更合理。
        // 宿主内部幂等，已就绪时立即返回。
        if (!IsAvailable)
        {
            await _host.LoadAsync(ct).ConfigureAwait(false);
        }

        var system = await _prompts.LoadAsync(mode, ct).ConfigureAwait(false);
        var prompt = system + "\n" + original;
        var result = await _host.InvokeAsync(new TextRequest(prompt, 1024, InferencePurpose.Polish), ct)
            .ConfigureAwait(false);
        return PolishResponses.FromModel(original, result.Text, mode, result.Confidence, result.ElapsedMs, _polish);
    }

    public async Task<string> ExtractAsync(string text, string systemPrompt, int maxTokens, CancellationToken ct)
    {
        if (!IsAvailable)
        {
            return string.Empty;
        }

        var prompt = (systemPrompt ?? string.Empty) + "\n" + (text ?? string.Empty);
        var result = await _host.InvokeAsync(new TextRequest(prompt, maxTokens, InferencePurpose.Extract), ct)
            .ConfigureAwait(false);
        return (result.Text ?? string.Empty).Trim();
    }

    public async Task<string> ReminderChatAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var prompt = string.Join('\n', messages.Select(message => message.Role + "\n" + message.Content));
        var result = await _host.InvokeAsync(new TextRequest(prompt, 1024, InferencePurpose.Reminder), ct)
            .ConfigureAwait(false);
        return (result.Text ?? string.Empty).Trim();
    }
}
