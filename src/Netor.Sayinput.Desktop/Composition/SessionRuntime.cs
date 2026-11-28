using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Application.Reminders;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Infrastructure.Audio;

namespace Netor.Sayinput.Desktop.Composition;

/// <summary>
/// 把主循环、音频切句、全局热键和提醒检查一起跑。各自退出条件由同一个取消令牌控制。
/// </summary>
public sealed class SessionRuntime
{
    private readonly PipelineHostedService _pipeline;
    private readonly AudioPump _pump;
    private readonly IGlobalHotkey _hotkey;
    private readonly ReminderScheduler _reminders;
    private readonly NagCoordinator _nag;
    private readonly ISpeechService _speech;

    public SessionRuntime(
        PipelineHostedService pipeline,
        AudioPump pump,
        IGlobalHotkey hotkey,
        ReminderScheduler reminders,
        NagCoordinator nag,
        ISpeechService speech)
    {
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
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.WhenAll(
                _pipeline.RunAsync(cancellationToken),
                _pump.RunAsync(cancellationToken),
                _hotkey.RunAsync(cancellationToken),
                _reminders.RunAsync(cancellationToken),
                _nag.RunAsync(cancellationToken)).ConfigureAwait(false);
        }
        finally
        {
            _speech.CancelAll();
        }
    }
}
