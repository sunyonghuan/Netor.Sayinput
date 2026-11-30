using Microsoft.Extensions.Logging;
using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Application.Reminders;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Desktop.Composition;

/// <summary>
/// 把主循环、音频切句、全局热键和提醒检查一起跑。各自退出条件由同一个取消令牌控制。
/// 每条循环独立跑：任一循环异常退出只记录日志，不牵连其它循环。
/// 以前用 Task.WhenAll 合跑，切句或热键抛一次异常就会让主循环一起退出，
/// 界面永久停在「正在说话…」，按发送也无人消费（03 §8、§14）。
/// </summary>
public sealed class SessionRuntime
{
    private readonly PipelineHostedService _pipeline;
    private readonly AudioPump _pump;
    private readonly IGlobalHotkey _hotkey;
    private readonly ReminderScheduler _reminders;
    private readonly NagCoordinator _nag;
    private readonly ISpeechService _speech;
    private readonly ILogger<SessionRuntime>? _logger;

    public SessionRuntime(
        PipelineHostedService pipeline,
        AudioPump pump,
        IGlobalHotkey hotkey,
        ReminderScheduler reminders,
        NagCoordinator nag,
        ISpeechService speech,
        ILogger<SessionRuntime>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(pump);
        ArgumentNullException.ThrowIfNull(hotkey);
        ArgumentNullException.ThrowIfNull(reminders);
        ArgumentNullException.ThrowIfNull(nag);
        ArgumentNullException.ThrowIfNull(speech);
        _pipeline = pipeline;
        _pump = pump;
        _hotkey = hotkey;
        _reminders = reminders;
        _nag = nag;
        _speech = speech;
        _logger = logger;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _speech.PreloadAsync(Netor.Sayinput.Application.StateMachine.AppStateMachine.HotWakeCues, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await Task.WhenAll(
                SuperviseAsync("主循环", _pipeline.RunAsync, cancellationToken),
                SuperviseAsync("音频切句", _pump.RunAsync, cancellationToken),
                SuperviseAsync("全局热键", _hotkey.RunAsync, cancellationToken),
                SuperviseAsync("提醒调度", _reminders.RunAsync, cancellationToken),
                SuperviseAsync("催办", _nag.RunAsync, cancellationToken)).ConfigureAwait(false);
        }
        finally
        {
            _speech.CancelAll();
        }
    }

    /// <summary>单条循环的守护壳：异常只记录，不让兄弟循环一起结束。</summary>
    private async Task SuperviseAsync(
        string name,
        Func<CancellationToken, Task> loop,
        CancellationToken cancellationToken)
    {
        try
        {
            await loop(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "[Session] {Name} 循环异常退出，其它循环继续运行。", name);
        }
        finally
        {
            _logger?.LogInformation("[Session] {Name} 循环已结束。", name);
        }
    }
}
