using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>创建共用同一个宿主的进程内转写与整理引擎。</summary>
public static class InProcessInferenceFactory
{
    public static InProcessInferencePair Create(
        AsrOptions asr,
        PolishOptions polish,
        PathResolver paths,
        ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(asr);
        ArgumentNullException.ThrowIfNull(polish);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        var host = new LlamaInProcessHost(asr, polish, paths, loggerFactory.CreateLogger<LlamaInProcessHost>());
        var asrLogger = loggerFactory.CreateLogger<InProcessPolishEngine>();
        return new InProcessInferencePair(
            new InProcessAsrEngine(host, asr),
            new InProcessPolishEngine(host, polish, paths, asrLogger),
            host);
    }
}

/// <summary>转写、整理和共享宿主。释放转写引擎时会释放宿主。</summary>
public sealed class InProcessInferencePair
{
    public InProcessInferencePair(InProcessAsrEngine asr, InProcessPolishEngine polish, IInferenceHost host)
    {
        Asr = asr;
        Polish = polish;
        Host = host;
    }

    public InProcessAsrEngine Asr { get; }

    public InProcessPolishEngine Polish { get; }

    public IInferenceHost Host { get; }
}
