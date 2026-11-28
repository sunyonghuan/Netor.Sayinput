using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Reminders;

/// <summary>
/// 到点后的催办循环。同一时刻只跑一轮，新到点的提醒并进这一轮。
/// 应答词由调用方确认；到上限、休眠或退出只停止，不把提醒标成已确认。
/// 本类不合成语音。
/// </summary>
public sealed class NagCoordinator
{
    public const int DefaultMaxRepeats = 20;

    private readonly IReminderService _reminders;
    private readonly PipelineChannel _channel;
    private readonly AppStateMachine _machine;
    private readonly INagAnnouncer _announcer;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly int _maxRepeats;
    private readonly object _gate = new();
    private Session? _session;
    private CancellationToken _lifetime;

    public NagCoordinator(
        IReminderService reminders,
        PipelineChannel channel,
        AppStateMachine machine,
        INagAnnouncer? announcer = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        int maxRepeats = DefaultMaxRepeats)
    {
        ArgumentNullException.ThrowIfNull(reminders);
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(machine);
        _reminders = reminders;
        _channel = channel;
        _machine = machine;
        _announcer = announcer ?? NullNagAnnouncer.Instance;
        _delay = delay ?? ((span, token) => Task.Delay(span, token));
        _maxRepeats = maxRepeats < 1 ? DefaultMaxRepeats : maxRepeats;
        _reminders.Due2 += OnDue;
    }

    public bool IsNagging
    {
        get
        {
            lock (_gate)
            {
                return _session is { Completed: false };
            }
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        _lifetime = cancellationToken;
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            _reminders.Due2 -= OnDue;
            StopWithoutAck(postFinished: true);
        }
    }

    /// <summary>应答词。确认本轮全部提醒，不再发催办结束事件。</summary>
    public async Task AcknowledgeAsync(CancellationToken cancellationToken)
    {
        if (!Detach(out var session))
        {
            return;
        }

        session.Cancel();
        await PersistAsync(session, acknowledge: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 休眠、退出或进程停止。不确认提醒。
    /// <paramref name="postFinished"/> 为真时发 <see cref="NagFinishedEvent"/>。
    /// </summary>
    public void StopWithoutAck(bool postFinished)
    {
        if (!Detach(out var session))
        {
            return;
        }

        session.Cancel();
        _ = PersistAsync(session, acknowledge: false, CancellationToken.None);
        if (postFinished)
        {
            _channel.TryWrite(new NagFinishedEvent(_machine.WokenByNag));
        }
    }

    private void OnDue(object? sender, Reminder reminder)
    {
        Session session;
        var start = false;
        lock (_gate)
        {
            if (_session is null || _session.Completed)
            {
                _session = session = new Session(reminder, _maxRepeats);
                start = true;
            }
            else
            {
                _session.Add(reminder);
                return;
            }
        }

        if (start)
        {
            _ = Task.Run(() => LoopAsync(session));
        }
    }

    private async Task LoopAsync(Session session)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime, session.Token);
        var token = linked.Token;
        try
        {
            while (!token.IsCancellationRequested && session.Rounds < session.MaxRepeats)
            {
                TryPostStart(session);
                _announcer.Announce(session.NextPhrase());
                if (session.Rounds >= session.MaxRepeats || token.IsCancellationRequested)
                {
                    break;
                }

                await _delay(session.Interval, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (session.TryComplete())
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_session, session))
                    {
                        _session = null;
                    }
                }

                await PersistAsync(session, acknowledge: false, CancellationToken.None).ConfigureAwait(false);
                _channel.TryWrite(new NagFinishedEvent(_machine.WokenByNag));
            }
        }
    }

    private void TryPostStart(Session session)
    {
        if (session.StartPosted)
        {
            return;
        }

        var status = _machine.Current.Status;
        if (status is not (AppState.Sleeping or AppState.Listening or AppState.Reminding))
        {
            return;
        }

        if (_channel.TryWrite(new NagStartedEvent(session.Primary)))
        {
            session.StartPosted = true;
        }
    }

    private bool Detach(out Session session)
    {
        lock (_gate)
        {
            session = _session!;
            if (_session is null || !_session.TryComplete())
            {
                session = null!;
                return false;
            }

            _session = null;
            return true;
        }
    }

    private async Task PersistAsync(Session session, bool acknowledge, CancellationToken cancellationToken)
    {
        foreach (var item in session.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _reminders.UpdateAsync(item with
                {
                    IsAcknowledged = acknowledge || item.IsAcknowledged,
                    NagCount = item.NagCount + session.Rounds,
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // 催办停掉比记流水重要。正文不写日志。
            }
        }
    }

    private sealed class Session
    {
        private readonly object _gate = new();
        private readonly List<Reminder> _items = [];
        private readonly CancellationTokenSource _stop = new();
        private int _completed;

        public Session(Reminder first, int maxRepeats)
        {
            _items.Add(first);
            MaxRepeats = maxRepeats;
        }

        public int MaxRepeats { get; }

        public int Rounds { get; private set; }

        public bool Completed => Volatile.Read(ref _completed) == 1;

        public bool StartPosted { get; set; }

        public CancellationToken Token => _stop.Token;

        public Reminder Primary
        {
            get
            {
                lock (_gate)
                {
                    return _items[0];
                }
            }
        }

        public IReadOnlyList<Reminder> Items
        {
            get
            {
                lock (_gate)
                {
                    return _items.ToArray();
                }
            }
        }

        public TimeSpan Interval
        {
            get
            {
                lock (_gate)
                {
                    var seconds = _items.Min(item => item.NagIntervalSeconds);
                    if (seconds < 1)
                    {
                        seconds = 60;
                    }

                    return TimeSpan.FromSeconds(seconds);
                }
            }
        }

        public void Add(Reminder reminder)
        {
            lock (_gate)
            {
                if (_items.TrueForAll(item => item.Id != reminder.Id))
                {
                    _items.Add(reminder);
                }
            }
        }

        public string NextPhrase()
        {
            lock (_gate)
            {
                var lines = new List<string>();
                foreach (var item in _items)
                {
                    var line = NagPhraseBook.Phrase(item.Text, Rounds);
                    if (!lines.Contains(line, StringComparer.Ordinal))
                    {
                        lines.Add(line);
                    }
                }

                Rounds++;
                return string.Join('、', lines);
            }
        }

        public bool TryComplete() => Interlocked.Exchange(ref _completed, 1) == 0;

        public void Cancel() => _stop.Cancel();
    }
}
