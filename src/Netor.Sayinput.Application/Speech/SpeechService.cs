using System.Globalization;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Application.Speech;

/// <summary>
/// 播报队列。后台合成、播放，并把起止告诉回声抑制（03 §13、FR-TTS-02、FR-TTS-05、FR-TTS-06）。
/// 打断按 03 §13.2 立即恢复输入，不留尾音。自然结束才进入尾音保护。
/// </summary>
public sealed class SpeechService : ISpeechService, IAsyncDisposable
{
    public const int QueueCapacity = 32;

    private readonly ISpeechSynthesizer _synthesizer;
    private readonly IAudioPlayer _player;
    private readonly IEchoGuard _echo;
    private readonly IAppSettings _settings;
    private readonly TimeProvider _clock;
    private readonly CueAudioCache _cache;
    private readonly object _gate = new();
    private readonly LinkedList<Utterance> _queue = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _worker;
    private CancellationTokenSource? _current;
    private int _enabled = 1;
    private int _generation;
    private int _disposed;
    private long _sequence;

    public SpeechService(
        ISpeechSynthesizer synthesizer,
        IAudioPlayer player,
        IEchoGuard echo,
        IAppSettings settings,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(synthesizer);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(echo);
        ArgumentNullException.ThrowIfNull(settings);
        _synthesizer = synthesizer;
        _player = player;
        _echo = echo;
        _settings = settings;
        _clock = clock ?? TimeProvider.System;
        _cache = new CueAudioCache(settings.Current.Speech.CacheSize);
        _settings.Changed += OnSettingsChanged;
        _worker = Task.Run(RunAsync);
    }

    public bool IsEnabled
    {
        get => Volatile.Read(ref _enabled) == 1 && Allows(_settings.Current);
        set
        {
            Volatile.Write(ref _enabled, value ? 1 : 0);
            if (!value)
                CancelAll();
        }
    }

    public void Enqueue(string text, CuePriority priority = CuePriority.Normal) =>
        Offer(text, priority, CancellationToken.None);

    public Task SpeakAsync(string text, CancellationToken cancellationToken)
    {
        var utterance = Offer(text, CuePriority.Normal, cancellationToken);
        return utterance?.Done ?? Task.CompletedTask;
    }

    public void CancelAll()
    {
        List<Utterance> pending;
        CancellationTokenSource? current;
        lock (_gate)
        {
            Interlocked.Increment(ref _generation);
            pending = new List<Utterance>(_queue.Count);
            while (_queue.First is { } node)
            {
                pending.Add(node.Value);
                _queue.RemoveFirst();
            }

            current = _current;
            _current = null;
        }

        for (var i = 0; i < pending.Count; i++)
            pending[i].Finish();

        try
        {
            current?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        _player.StopAll();
        _echo.CancelPlayback();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        _settings.Changed -= OnSettingsChanged;
        _lifetime.Cancel();
        _signal.Release();
        CancelAll();
        try
        {
            await _worker.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        _lifetime.Dispose();
        _signal.Dispose();
    }

    private Utterance? Offer(string text, CuePriority priority, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) == 1 || string.IsNullOrWhiteSpace(text) || !IsEnabled)
            return null;

        var utterance = new Utterance(text.Trim(), priority, Interlocked.Increment(ref _sequence), cancellationToken);
        List<Utterance>? dropped = null;
        lock (_gate)
        {
            Insert(utterance);
            while (_queue.Count > QueueCapacity)
            {
                dropped ??= [];
                var oldest = Oldest();
                _queue.Remove(oldest);
                dropped.Add(oldest.Value);
            }
        }

        if (dropped is not null)
        {
            for (var i = 0; i < dropped.Count; i++)
                dropped[i].Finish();
        }

        _signal.Release();
        return utterance;
    }

    private void Insert(Utterance utterance)
    {
        if (utterance.Priority == CuePriority.Low)
        {
            _queue.AddLast(utterance);
            return;
        }

        var node = _queue.First;
        while (node is not null && (utterance.Priority == CuePriority.High
                   ? node.Value.Priority == CuePriority.High
                   : node.Value.Priority != CuePriority.Low))
        {
            node = node.Next;
        }

        if (node is null)
            _queue.AddLast(utterance);
        else
            _queue.AddBefore(node, utterance);
    }

    private LinkedListNode<Utterance> Oldest()
    {
        var oldest = _queue.First!;
        for (var node = oldest.Next; node is not null; node = node.Next)
        {
            if (node.Value.Sequence < oldest.Value.Sequence)
                oldest = node;
        }

        return oldest;
    }

    private Utterance? Take()
    {
        lock (_gate)
        {
            if (_queue.First is not { } node)
                return null;

            _queue.RemoveFirst();
            return node.Value;
        }
    }

    private async Task RunAsync()
    {
        while (!_lifetime.IsCancellationRequested)
        {
            Utterance? item = null;
            try
            {
                await _signal.WaitAsync(_lifetime.Token).ConfigureAwait(false);
                if (_lifetime.IsCancellationRequested)
                    break;

                item = Take();
                if (item is null)
                    continue;

                await PlayOneAsync(item).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                item?.Finish();
                break;
            }
            catch (Exception)
            {
                item?.Finish();
            }
        }

        while (Take() is { } leftover)
            leftover.Finish();
    }

    private async Task PlayOneAsync(Utterance item)
    {
        try
        {
            if (item.IsCancelled || !IsEnabled)
                return;

            var generation = Volatile.Read(ref _generation);
            var audio = await GetAudioAsync(item, generation).ConfigureAwait(false);
            if (audio is null || audio.Format != AudioFormat.WavPcm16 || item.IsCancelled || !IsEnabled)
                return;
            if (generation != Volatile.Read(ref _generation))
                return;

            using var play = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, item.Token);
            if (!TryAttach(play, generation))
                return;

            var began = false;
            var natural = false;
            try
            {
                _echo.BeginPlayback();
                began = true;
                await _player.PlayAsync(audio, play.Token).ConfigureAwait(false);
                natural = generation == Volatile.Read(ref _generation)
                    && !item.IsCancelled
                    && !play.IsCancellationRequested;
            }
            catch (OperationCanceledException)
            {
                natural = false;
            }
            catch (Exception)
            {
                natural = false;
            }
            finally
            {
                Detach(play);
                if (began && natural)
                    _echo.EndPlayback(_clock.GetUtcNow());
                else if (began && generation == Volatile.Read(ref _generation))
                    _echo.CancelPlayback();
            }
        }
        finally
        {
            item.Finish();
        }
    }

    private async Task<SynthesizedAudio?> GetAudioAsync(Utterance item, int generation)
    {
        var speech = _settings.Current.Speech;
        var rate = speech.Rate > 0 ? speech.Rate : 1;
        var voice = string.IsNullOrWhiteSpace(speech.VoiceName) ? null : speech.VoiceName;
        var key = CacheKey(item.Text, rate, voice);
        if (_cache.TryGet(key, out var cached))
            return cached;

        using var synth = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, item.Token);
        if (!TryAttach(synth, generation))
            return null;

        try
        {
            var audio = await _synthesizer.SynthesizeAsync(
                item.Text,
                new SynthesisOptions(VoiceName: voice, Rate: rate),
                synth.Token).ConfigureAwait(false);
            if (audio is not null && generation == Volatile.Read(ref _generation) && !item.IsCancelled)
                _cache.Store(key, audio);
            return audio;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            Detach(synth);
        }
    }

    private bool TryAttach(CancellationTokenSource source, int generation)
    {
        lock (_gate)
        {
            if (generation != Volatile.Read(ref _generation) || _lifetime.IsCancellationRequested)
                return false;

            _current = source;
            return true;
        }
    }

    private void Detach(CancellationTokenSource source)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_current, source))
                _current = null;
        }
    }

    private void OnSettingsChanged(object? sender, AppOptions options)
    {
        _cache.Resize(options.Speech.CacheSize);
        if (Volatile.Read(ref _enabled) == 0 || !Allows(options))
            CancelAll();
    }

    private static bool Allows(AppOptions options) => options.TtsEnabled && options.Speech.Enabled;

    private static string CacheKey(string text, double rate, string? voice) =>
        text + "\n" + rate.ToString("0.###", CultureInfo.InvariantCulture) + "\n" + (voice ?? string.Empty);

    private sealed class Utterance
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenRegistration _registration;
        private int _cancelled;
        private int _finished;

        public Utterance(string text, CuePriority priority, long sequence, CancellationToken cancellationToken)
        {
            Text = text;
            Priority = priority;
            Sequence = sequence;
            Token = cancellationToken;
            if (cancellationToken.CanBeCanceled)
            {
                _registration = cancellationToken.Register(static state =>
                {
                    var self = (Utterance)state!;
                    Volatile.Write(ref self._cancelled, 1);
                }, this);
            }
        }

        public string Text { get; }

        public CuePriority Priority { get; }

        public long Sequence { get; }

        public CancellationToken Token { get; }

        public bool IsCancelled => Volatile.Read(ref _cancelled) == 1 || Token.IsCancellationRequested;

        public Task Done => _done.Task;

        public void Finish()
        {
            if (Interlocked.Exchange(ref _finished, 1) == 1)
                return;

            _registration.Dispose();
            _done.TrySetResult();
        }
    }
}
