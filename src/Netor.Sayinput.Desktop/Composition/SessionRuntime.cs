using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Desktop.Composition;

/// <summary>
/// 把主循环与音频切句一起跑。两者各自读自己的队列，共同退出条件由同一个取消令牌控制。
/// </summary>
public sealed class SessionRuntime
{
    private readonly PipelineHostedService _pipeline;
    private readonly AudioPump _pump;

    public SessionRuntime(PipelineHostedService pipeline, AudioPump pump)
    {
        _pipeline = pipeline;
        _pump = pump;
    }

    public Task RunAsync(CancellationToken cancellationToken) =>
        Task.WhenAll(_pipeline.RunAsync(cancellationToken), _pump.RunAsync(cancellationToken));
}
