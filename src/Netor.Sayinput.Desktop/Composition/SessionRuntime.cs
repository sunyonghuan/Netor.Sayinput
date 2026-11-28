using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Desktop.Composition;

/// <summary>
/// 把主循环、音频切句和全局热键一起跑。三者各自读自己的队列，共同退出条件由同一个取消令牌控制。
/// </summary>
public sealed class SessionRuntime
{
    private readonly PipelineHostedService _pipeline;
    private readonly AudioPump _pump;
    private readonly IGlobalHotkey _hotkey;

    public SessionRuntime(PipelineHostedService pipeline, AudioPump pump, IGlobalHotkey hotkey)
    {
        ArgumentNullException.ThrowIfNull(hotkey);
        _pipeline = pipeline;
        _pump = pump;
        _hotkey = hotkey;
    }

    public Task RunAsync(CancellationToken cancellationToken) =>
        Task.WhenAll(
            _pipeline.RunAsync(cancellationToken),
            _pump.RunAsync(cancellationToken),
            _hotkey.RunAsync(cancellationToken));
}
