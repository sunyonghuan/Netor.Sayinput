using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>
/// 线上整理：把整理、读屏提词、提醒解析三件事一起发到 OpenAI 兼容 <c>/chat/completions</c>
/// （04 线上整理方案 §6.2）。
/// <para>
/// 配置按调用读取 <see cref="IAppSettings.Current"/>，因此改 Base URL、Key、Model、超时立即生效；
/// 只有切换 <see cref="PolishEngineKind"/> 本身需要重启，因为实现是启动时按配置注册的单例。
/// </para>
/// <para>
/// 不持有 LoRA，也不检查本地模型是否就绪：线上没有「引擎预热」这一层概念。
/// </para>
/// </summary>
internal sealed class OnlinePolishEngine : IPolishEngine
{
    private const string DefaultModel = "gpt-4o-mini";

    private readonly IAppSettings _settings;
    private readonly HttpChatTransport _transport;
    private readonly PathResolver _paths;
    private readonly ILogger _logger;
    private readonly object _promptGate = new();
    private PolishPromptCatalog? _prompts;
    private string? _promptDirectory;

    public OnlinePolishEngine(
        IAppSettings settings,
        HttpChatTransport transport,
        PathResolver paths,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(logger);
        _settings = settings;
        _transport = transport;
        _paths = paths;
        _logger = logger;
    }

    /// <summary>线上没有引擎预热：配置在每次调用时读取，不需要提前加载任何东西。</summary>
    public Task WarmupAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>只判断配置是否齐备，不发网络探测、不加载任何东西。</summary>
    public bool IsAvailable
    {
        get
        {
            var options = _settings.Current.Polish;
            return !string.IsNullOrWhiteSpace(options.OnlineBaseUrl)
                && !string.IsNullOrWhiteSpace(options.OnlineApiKey);
        }
    }

    public async Task<PolishResult> PolishAsync(string text, PolishMode mode, CancellationToken ct)
    {
        var original = text ?? string.Empty;
        if (PolishGuard.ShouldSkipModel(original))
        {
            return PolishResponses.Original(original, mode);
        }

        var options = RequireOptions();
        var model = ModelOf(options);

        // 每次整理打一行 Information：默认日志级别下 Debug 被过滤，用户无法从日志判断
        // 这次整理究竟是本地 LoRA 还是线上服务做的。提词与提醒解析不打，避免定时器刷屏。
        _logger.LogInformation("线上整理发起：模型 {Model}。", model);

        var system = await Prompts(options).LoadAsync(mode, ct).ConfigureAwait(false);
        var json = LlamaChatJson.WriteOnline(model, system, original);
        var completed = await SendAsync(options, json, ct).ConfigureAwait(false);
        _logger.LogInformation(
            "线上整理返回：{Chars} 字，耗时 {Elapsed} 毫秒。",
            completed.Text.Length,
            (int)completed.ElapsedMs);

        // 线上不请求 logprobs，Confidence 恒为 null，TextBufferService 天然跳过低置信标记。
        // FromModel 在这里只承担「模型返回空串 → 回退原文」，不限制改写幅度。
        return PolishResponses.FromModel(
            original,
            completed.Text,
            mode,
            confidence: null,
            completed.ElapsedMs,
            options);
    }

    /// <summary>
    /// 读屏提词。<paramref name="maxTokens"/> 在线上模式忽略：请求体不写 max_tokens，长度取服务端默认。
    /// 未配置时返回空串，不抛异常 —— 调用点已先判 <see cref="IsAvailable"/>，这里只是防御。
    /// </summary>
    public async Task<string> ExtractAsync(string text, string systemPrompt, int maxTokens, CancellationToken ct)
    {
        _ = maxTokens;
        if (!IsAvailable)
        {
            return string.Empty;
        }

        var options = RequireOptions();
        var json = LlamaChatJson.WriteOnline(ModelOf(options), systemPrompt ?? string.Empty, text ?? string.Empty);
        var completed = await SendAsync(options, json, ct).ConfigureAwait(false);
        return completed.Text.Trim();
    }

    public async Task<string> ReminderChatAsync(IReadOnlyList<ChatMessage> messages, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var options = RequireOptions();
        var json = LlamaChatJson.WriteOnline(ModelOf(options), messages);
        var completed = await SendAsync(options, json, ct).ConfigureAwait(false);
        return completed.Text.Trim();
    }

    private static string ModelOf(PolishOptions options) =>
        string.IsNullOrWhiteSpace(options.OnlineModel) ? DefaultModel : options.OnlineModel.Trim();

    /// <summary>发请求前的配置检查。缺项直接报可操作的提示，不发半截请求。</summary>
    private PolishOptions RequireOptions()
    {
        var options = _settings.Current.Polish;
        if (string.IsNullOrWhiteSpace(options.OnlineBaseUrl))
        {
            throw new AsrInferenceException("线上整理未配置 Base URL。");
        }

        if (string.IsNullOrWhiteSpace(options.OnlineApiKey))
        {
            throw new AsrInferenceException("线上整理未配置 API Key。");
        }

        if (!OnlineEndpoint.TryCreate(options.OnlineBaseUrl, out _))
        {
            throw new AsrInferenceException("线上整理 Base URL 无效，需要完整的 http 或 https 地址。");
        }

        return options;
    }

    private Task<LlamaCompletion> SendAsync(PolishOptions options, byte[] json, CancellationToken ct)
    {
        if (!OnlineEndpoint.TryCreate(options.OnlineBaseUrl, out var endpoint))
        {
            // RequireOptions 已校验过，这里只是兜底，正常不可达。
            throw new AsrInferenceException("线上整理 Base URL 无效，需要完整的 http 或 https 地址。");
        }

        var timeout = OnlineEndpoint.TimeoutOf(options.OnlineTimeoutSeconds);
        _logger.LogDebug(
            "线上整理请求：{Endpoint}，模型 {Model}，超时 {Seconds} 秒。",
            endpoint.GetLeftPart(UriPartial.Path),
            ModelOf(options),
            (int)timeout.TotalSeconds);
        return _transport.SendAsync(endpoint, json, options.OnlineApiKey, timeout, ct);
    }

    /// <summary>提示词目录跟随当前 <c>polish.loraDir</c>；目录没变就复用同一个目录对象。</summary>
    private PolishPromptCatalog Prompts(PolishOptions options)
    {
        var directory = LoraMountPlan.ResolveDirectory(_paths, options.LoraDir);
        lock (_promptGate)
        {
            if (_prompts is not null && string.Equals(_promptDirectory, directory, StringComparison.Ordinal))
            {
                return _prompts;
            }

            _prompts = new PolishPromptCatalog(directory, _logger);
            _promptDirectory = directory;
            return _prompts;
        }
    }
}
