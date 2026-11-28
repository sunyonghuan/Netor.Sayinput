namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>在采集启动前准备唤醒词。失败必须降级，不得抛到启动路径之外。</summary>
public interface IWakeActivator
{
    Task PrepareAsync(CancellationToken ct);
}
