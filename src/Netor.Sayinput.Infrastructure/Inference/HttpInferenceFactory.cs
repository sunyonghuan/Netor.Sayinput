using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>创建一对共用会话的 HTTP 引擎。只有配置选择 HTTP 时才由组合根注册。</summary>
public static class HttpInferenceFactory
{
    public static HttpInferencePair Create(
        AsrOptions asr,
        PolishOptions polish,
        PathResolver paths,
        ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(asr);
        ArgumentNullException.ThrowIfNull(polish);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        var session = new LlamaHttpSession(asr, polish, paths, loggerFactory.CreateLogger<LlamaHttpSession>());
        return new HttpInferencePair(new HttpAsrEngine(session, asr), new HttpPolishEngine(session, polish));
    }
}

/// <summary>转写与整理的 HTTP 实现。释放任意一侧都会卸载共享会话。</summary>
public sealed class HttpInferencePair : IAsyncDisposable
{
    public HttpInferencePair(HttpAsrEngine asr, HttpPolishEngine polish)
    {
        Asr = asr;
        Polish = polish;
    }

    public HttpAsrEngine Asr { get; }

    public HttpPolishEngine Polish { get; }

    public ValueTask DisposeAsync() => Asr.DisposeAsync();
}
