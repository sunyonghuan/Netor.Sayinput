using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Input;

/// <summary>把按键边沿收成 PTT 按下或松开，失败时只提示，不拖垮主循环。</summary>
public sealed class GlobalHotkeyPump : IGlobalHotkey, IDisposable
{
    private readonly IAppSettings _settings;
    private readonly IPipelineEventIngress _ingress;
    private readonly ILogger _logger;
    private readonly IKeyEdgeSource _source;
    private readonly bool _ownsSource;
    private readonly object _pendingGate = new();
    private ChordTracker _tracker;
    private InputMode _mode;
    private AppOptions? _pending;
    private int _availabilityPosted;
    private HotkeyAvailability _reported = HotkeyAvailability.Unknown;
    private DateTimeOffset _nextWatch;
    private int _disposed;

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

    public string StatusText => Availability switch
    {
        HotkeyAvailability.Ready => "全局热键可用",
        HotkeyAvailability.Unknown => "正在检查全局热键权限",
        _ => UnavailableReason ?? "全局热键不可用",
    };

    public bool CanOpenPermissionSettings => _source.CanOpenPermissionSettings;

    public void OpenPermissionSettings() => _source.OpenPermissionSettings();

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        _settings.Changed += OnChanged;
        try
        {
            _source.Start();
            while (!cancellationToken.IsCancellationRequested)
            {
                ApplyPending();
                PublishAvailability();
                WatchChord();
                var sawEdge = false;
                while (_source.TryRead(out var edge))
                {
                    sawEdge = true;
                    Dispatch(edge);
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
            _ingress.TryPost(new PttPressedEvent { At = edge.At });
            return;
        }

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

    private void PublishAvailability()
    {
        var availability = _source.Availability;
        if (availability == _reported)
        {
            return;
        }

        _reported = availability;
        AvailabilityChanged?.Invoke(this, EventArgs.Empty);
        if (availability == HotkeyAvailability.Unknown)
        {
            return;
        }

        if (availability == HotkeyAvailability.Ready)
        {
            _logger.LogInformation("全局热键已安装");
            if (_tracker.Count == 0)
            {
                PostOnce("未配置按住说话快捷键");
            }

            return;
        }

        var reason = _source.UnavailableReason ?? "全局热键不可用";
        _logger.LogWarning("全局热键不可用：{Reason}", reason);
        PostOnce(reason);
    }

    private void WatchChord()
    {
        var now = DateTimeOffset.UtcNow;
        if (now < _nextWatch)
        {
            return;
        }

        _nextWatch = now.AddMilliseconds(500);
        if (!_tracker.IsActive)
        {
            return;
        }

        foreach (var key in _tracker.CopyRequired())
        {
            if (_source.IsKeyDown(key) != false)
            {
                continue;
            }

            Dispatch(new KeyEdge(key, false, now));
            return;
        }

        var limit = TimeSpan.FromSeconds(_settings.Current.Ptt.MaxTalkSeconds);
        if (!HotkeyWatch.ShouldForceEnd(_tracker.IsActive, _tracker.PressedAt, now, limit))
        {
            return;
        }

        _ = _tracker.CancelHold(now);
    }

    private void PostOnce(string text)
    {
        if (Interlocked.Exchange(ref _availabilityPosted, 1) == 0)
        {
            _ingress.TryPost(new WarningRaisedEvent(text, TimeSpan.FromSeconds(8)));
        }
    }

    private void ApplySwallow(AppOptions options) =>
        _source.SetWindowsSwallow(
            options.Ptt.SuppressWindowsKey && _tracker.ContainsLeftWindows,
            options.Ptt.SuppressWindowsKey && _tracker.ContainsRightWindows);
}
