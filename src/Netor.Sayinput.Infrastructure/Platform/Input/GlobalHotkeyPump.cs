using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

/// <summary>把按键边沿收成 PTT 按下或松开，失败时只提示，不拖垮主循环。</summary>
public sealed partial class GlobalHotkeyPump : IGlobalHotkey, IDisposable
{
    private readonly IAppSettings _settings;
    private readonly IPipelineEventIngress _ingress;
    private readonly ILogger _logger;
    private readonly IKeyEdgeSource _source;
    private readonly bool _ownsSource;
    private readonly object _pendingGate = new();
    private readonly ChordCapture _capture = new();
    private readonly Dictionary<string, bool> _polled = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _upVotes = new(StringComparer.Ordinal);

    private ChordTracker _tracker;
    private InputMode _mode;
    private AppOptions? _pending;
    private int _availabilityPosted;
    private HotkeyAvailability _reported = HotkeyAvailability.Unknown;
    private DateTimeOffset _nextWatch;
    private int _disposed;
    private bool _captureBaseline;
    private int _pollNoted;
    private int _armRequested;

    public GlobalHotkeyPump(IAppSettings settings, IPipelineEventIngress ingress, ILogger<GlobalHotkeyPump> logger)
        : this(settings, ingress, logger, null)
    {
    }

    internal GlobalHotkeyPump(IAppSettings settings, IPipelineEventIngress ingress, ILogger logger, IKeyEdgeSource? source)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(ingress);
        ArgumentNullException.ThrowIfNull(logger);
        _settings = settings;
        _ingress = ingress;
        _logger = logger;
        _ownsSource = source is null;
        _source = source ?? PlatformKeyEdgeSource.Create();
        var options = settings.Current;
        _tracker = new ChordTracker(options.Ptt.Keys);
        _mode = options.InputMode;
        ApplySwallow(options);
        _source.SetChord(options.Ptt.Keys);
    }

    public HotkeyAvailability Availability => _source.Availability;

    public string? UnavailableReason => _source.UnavailableReason;
    public event EventHandler? AvailabilityChanged;

    public event EventHandler<HotkeyChordCapturedEventArgs>? ChordCaptured;

    public string StatusText => Availability switch
    {
        HotkeyAvailability.Ready => "全局热键可用",
        HotkeyAvailability.Unknown => "正在检查全局热键权限",
        _ => UnavailableReason ?? "全局热键不可用",
    };

    public bool CanOpenPermissionSettings => _source.CanOpenPermissionSettings;

    public void OpenPermissionSettings() => _source.OpenPermissionSettings();

    public void ArmChordCapture() => Interlocked.Exchange(ref _armRequested, 1);

    private void ApplyArm()
    {
        if (Interlocked.Exchange(ref _armRequested, 0) == 0)
        {
            return;
        }

        _polled.Clear();
        _captureBaseline = false;
        _capture.Arm();
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        _settings.Changed += OnChanged;
        try
        {
            _source.Start();
            while (!cancellationToken.IsCancellationRequested)
            {
                ApplyPending();
                ApplyArm();
                PublishAvailability();
                WatchChord();
                PollKeys();
                var sawEdge = false;
                while (_source.TryRead(out var edge))
                {
                    sawEdge = true;
                    Take(edge);
                }

                if (!sawEdge)
                {
                    await Task.Delay(15, cancellationToken).ConfigureAwait(false);
                }
            }

        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            _logger.LogError(error, "全局热键监听失败");
            _ingress.TryPost(new WarningRaisedEvent("全局热键监听失败", TimeSpan.FromSeconds(8)));
        }
        finally
        {
            _settings.Changed -= OnChanged;
            ReleaseIfHeld();
            Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        if (_ownsSource)
        {
            _source.Dispose();
        }
    }

    private void OnChanged(object? sender, AppOptions options)
    {
        lock (_pendingGate)
        {
            _pending = options;
        }
    }

    private void ApplyPending()
    {
        AppOptions? next;
        lock (_pendingGate)
        {
            next = _pending;
            _pending = null;
        }

        if (next is null)
        {
            return;
        }

        var held = _tracker.Replace(next.Ptt.Keys, DateTimeOffset.UtcNow);
        if (held is not null && _mode == InputMode.PushToTalk)
        {
            _ingress.TryPost(new PttReleasedEvent(held.Value) { At = DateTimeOffset.UtcNow });
        }

        _mode = next.InputMode;
        _source.SetChord(next.Ptt.Keys);
        ApplySwallow(next);
        if (!_capture.IsArmed)
        {
            _polled.Clear();
        }
    }

    private void PollKeys()
    {
        if (_capture.IsArmed)
        {
            PollCapture();
            return;
        }

        foreach (var key in _tracker.CopyRequired())
        {
            NotePoll(key);
        }
    }

    private void PollCapture()
    {
        var seeding = !_captureBaseline;
        foreach (var key in ChordCapture.Keys)
        {
            var state = _source.IsKeyDown(key);
            if (state is null)
            {
                continue;
            }

            if (seeding || !_polled.TryGetValue(key, out var previous))
            {
                _polled[key] = state.Value;
                continue;
            }

            if (previous == state.Value)
            {
                continue;
            }

            _polled[key] = state.Value;
            Take(new KeyEdge(key, state.Value, DateTimeOffset.UtcNow));
        }

        _captureBaseline = true;
    }

    private void NotePoll(string key)
    {
        var state = _source.IsKeyDown(key);
        if (state is null)
        {
            return;
        }

        if (!_polled.TryGetValue(key, out var previous))
        {
            _polled[key] = state.Value;
            return;
        }

        if (state.Value)
        {
            _upVotes[key] = 0;
            if (previous)
            {
                return;
            }

            _polled[key] = true;
            if (Interlocked.Exchange(ref _pollNoted, 1) == 0)
            {
                _logger.LogInformation("低级钩子没有边沿，改由按键状态监听");
            }

            Take(new KeyEdge(key, true, DateTimeOffset.UtcNow));
            return;
        }

        if (!previous)
        {
            return;
        }

        var votes = _upVotes.GetValueOrDefault(key) + 1;
        _upVotes[key] = votes;
        if (votes < 8)
        {
            return;
        }

        _upVotes[key] = 0;
        _polled[key] = false;
        Take(new KeyEdge(key, false, DateTimeOffset.UtcNow));
    }


    private void Take(KeyEdge edge)
    {
        if (!edge.IsDown && _source.IsKeyDown(edge.Key) == true)
        {
            _polled[edge.Key] = true;
            _upVotes[edge.Key] = 0;
            return;
        }

        _polled[edge.Key] = edge.IsDown;
        if (edge.IsDown)
        {
            _upVotes[edge.Key] = 0;
        }

        if (_capture.Observe(edge.Key, edge.IsDown, out var done))
        {
            if (done is not null)
            {
                ChordCaptured?.Invoke(this, new HotkeyChordCapturedEventArgs(done));
            }

            return;
        }

        Dispatch(edge);
    }


    private void Dispatch(KeyEdge edge)
    {
        var decision = _tracker.Observe(edge.Key, edge.IsDown, edge.At);
        if (decision.Signal == ChordSignal.None)
        {
            return;
        }

        if (_mode == InputMode.VoiceWake)
        {
            if (decision.Signal == ChordSignal.Pressed)
            {
                _ingress.TryPost(new WarningRaisedEvent("当前是唤醒态，按住说话快捷键不接管", TimeSpan.FromSeconds(5)));
            }

            return;
        }

        if (decision.Signal == ChordSignal.Pressed)
        {
            _logger.LogInformation("按住说话已按下");
            _ingress.TryPost(new PttPressedEvent { At = edge.At });
            return;
        }

        _logger.LogInformation("按住说话已松开，按住 {Seconds:0.00} 秒", decision.HeldSeconds);
        _ingress.TryPost(new PttReleasedEvent(decision.HeldSeconds) { At = edge.At });

    }

    private void ReleaseIfHeld()
    {
        var held = _tracker.Replace([], DateTimeOffset.UtcNow);
        if (held is not null && _mode == InputMode.PushToTalk)
        {
            _ingress.TryPost(new PttReleasedEvent(held.Value) { At = DateTimeOffset.UtcNow });
        }
    }

}
