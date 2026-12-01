using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>
/// 进程内整理外壳。与转写共用调用方传入的同一个 <see cref="IInferenceHost"/>。
/// 宿主未就绪时，提词返回空串且不调用 <see cref="IInferenceHost.LoadAsync"/>。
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

    public async Task<PolishResult> PolishAsync(string text, PolishMode mode, CancellationToken ct)
    {
        var original = text ?? string.Empty;
        if (PolishGuard.ShouldSkipModel(original))
        {
            return PolishResponses.Original(original, mode);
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
