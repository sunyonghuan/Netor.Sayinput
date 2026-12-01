using System.Threading.Channels;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Providers.Mosslive;

/// <summary>
/// 一次转写会话：把 <c>SessionStart</c>…<c>SessionEnd</c> 之间的上行音频转成
/// <c>Partial</c> / <c>Final</c> 帧。上游是 MOSS-Live 实时对话，本类**只取上行转写文本**，
/// 服务端下发的语音与模型回答一律忽略。
/// </summary>
/// <remarks>
/// 会话内部状态（段号、快照、序号）只由事件泵写；<see cref="CompleteAsync"/> 先停泵再收尾，
/// 因此不存在多写者竞争，无需加锁（03 §9 硬性约定 6：读写各自独立任务，不持锁跨等待）。
/// </remarks>
internal sealed class MossConversation : IAsyncDisposable
{
    /// <summary>上行音频缓冲：250 帧 ≈ 10 s。连接建立期间主进程已在推流，容量据此留足。</summary>
    private const int AudioCapacity = 250;

    /// <summary>已无未定稿音频时，等一个在途 <c>Done</c> 的宽限。</summary>
    private static readonly TimeSpan IdleGrace = TimeSpan.FromMilliseconds(250);

    private readonly MossConfig _config;
    private readonly MossFrameWriter _writer;
    private readonly Channel<ReadOnlyMemory<byte>> _audio = Channel.CreateBounded<ReadOnlyMemory<byte>>(
        new BoundedChannelOptions(AudioCapacity)
        {
            // 满时丢新帧而不是阻塞读取循环：绝不因为上游慢而卡住 stdin（03 §8）。
            // 取「丢新」而非「丢旧」是为保持已排队音频的时间连续性，便于定位接入问题。
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = true,
        });

    private readonly SemaphoreSlim _doneSignal = new(0, 1);
    private readonly CancellationTokenSource _pumpCts = new();

    private MossLiveClient? _client;
    private Task _audioPump = Task.CompletedTask;
    private Task _eventPump = Task.CompletedTask;

    private int _segmentId;
    private int _seq;
    private string _snapshot = string.Empty;
    private bool _snapshotDirty;
    private int _chunksSinceDone;
    private int _turns;

    public MossConversation(MossConfig config, MossFrameWriter writer)
    {
        _config = config;
        _writer = writer;
    }

    /// <summary>
    /// 建连并下发 <c>Ready</c>。失败时已自行下发 <c>Failed</c> 与 <c>Closed</c>，返回 false。
    /// 主进程在收到 <c>Ready</c> 之前不会发送音频（03 §5.4）。
    /// </summary>
    public async Task<bool> OpenAsync(string sessionId, CancellationToken cancellationToken)
    {
        var client = new MossLiveClient();
        _client = client;

        try
        {
            await client.ConnectAsync(_config, cancellationToken).ConfigureAwait(false);
        }
        catch (MossUpstreamException ex)
        {
            await Console.Error.WriteLineAsync($"mosslive 建连失败（{ex.Code}）：{ex.Message}").ConfigureAwait(false);
            await _writer.WriteFailedAsync(ex.Code, ex.Message, cancellationToken).ConfigureAwait(false);
            await _writer.WriteClosedAsync(SpeechCloseReason.Failed, cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (System.Net.WebSockets.WebSocketException ex)
        {
            await Console.Error.WriteLineAsync($"mosslive 建连中断：{ex.Message}").ConfigureAwait(false);
            await _writer.WriteFailedAsync(SpeechErrorCode.ProviderConnectFailed, "无法连接语音服务", cancellationToken)
                .ConfigureAwait(false);
            await _writer.WriteClosedAsync(SpeechCloseReason.Failed, cancellationToken).ConfigureAwait(false);
            return false;
        }

        await _writer.WriteReadyAsync(sessionId, cancellationToken).ConfigureAwait(false);

        _audioPump = Task.Run(() => PumpAudioAsync(client, _pumpCts.Token), CancellationToken.None);
        _eventPump = Task.Run(() => PumpEventsAsync(client, _pumpCts.Token), CancellationToken.None);
        return true;
    }

    /// <summary>入队一帧音频。满时计丢帧；不阻塞调用方（03 §8）。</summary>
    public void Enqueue(ReadOnlyMemory<byte> chunk)
    {
        if (_audio.Writer.TryWrite(chunk))
        {
            _chunksSinceDone++;
        }
        else
        {
            _writer.CountDropped();
        }
    }

    private async Task PumpAudioAsync(MossLiveClient client, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var chunk in _audio.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await client.SendAudioAsync(chunk, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 会话收尾。
        }
        catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or ObjectDisposedException)
        {
            await Console.Error.WriteLineAsync("mosslive 上行音频中断：" + ex.Message).ConfigureAwait(false);
        }
    }

    /// <summary>把上游事件翻成下行帧。静默忽略与转写无关的事件（含全部二进制音频）。</summary>
    private async Task PumpEventsAsync(MossLiveClient client, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var upstream in client.Events.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await OnUpstreamAsync(upstream, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 会话收尾。
        }
    }

    private async Task OnUpstreamAsync(MossEvent upstream, CancellationToken cancellationToken)
    {
        switch (upstream.Kind)
        {
            case MossEventKind.Partial:
                await OnPartialAsync(upstream.Text, cancellationToken).ConfigureAwait(false);
                return;

            case MossEventKind.Done:
                await OnDoneAsync(upstream.Text, cancellationToken).ConfigureAwait(false);
                return;

            case MossEventKind.Revised:
                // 契约规定一段只发一次 Final（03 §5.6），修订无法回撤已下发的终稿。
                // 首版忽略并在 stderr 留痕：主进程收到 Closed 后即结束本会话。
                await Console.Error.WriteLineAsync(
                    $"mosslive 忽略事后修订（{upstream.Text.Length} 字符）").ConfigureAwait(false);
                return;

            case MossEventKind.Closing:
                await Console.Error.WriteLineAsync("mosslive 上游即将关闭连接：" + upstream.Detail).ConfigureAwait(false);
                return;

            case MossEventKind.Error:
                await _writer.WriteFailedAsync(
                    SpeechErrorCode.UpstreamClosed,
                    string.IsNullOrWhiteSpace(upstream.Text) ? "语音服务中断" : upstream.Text,
                    cancellationToken).ConfigureAwait(false);
                return;

            case MossEventKind.Disconnected:
                return;
        }
    }

    /// <summary>快照语义（manifest 声明 <c>snapshot</c>）：<c>text</c> 即该段到目前为止的完整文本。</summary>
    private async Task OnPartialAsync(string text, CancellationToken cancellationToken)
    {
        if (text.Length == 0)
        {
            return;
        }

        _snapshot = text;
        _snapshotDirty = true;
        await _writer.WritePartialAsync(_segmentId, _seq, text, cancellationToken).ConfigureAwait(false);
        _seq++;
    }

    private async Task OnDoneAsync(string text, CancellationToken cancellationToken)
    {
        var final = text.Length > 0 ? text : _snapshot;
        _snapshot = string.Empty;
        _snapshotDirty = false;

        if (final.Length > 0)
        {
            // seq 为该段最后一个已发 Partial 的序号；未发过为 -1（03 §5.6）。
            await _writer.WriteFinalAsync(_segmentId, _seq - 1, final, cancellationToken).ConfigureAwait(false);
            _turns++;
        }

        _segmentId++;
        _seq = 0;
        _chunksSinceDone = 0;
        TrySignalDone();
    }

    /// <summary>
    /// 收尾：等上行音频发完 → 关麦克风促使上游定稿 → 等 <c>Done</c> → 停泵 → 补发未定稿快照
    /// → <c>Closed(completed)</c>。上游不给终稿时用最后快照兜底，绝不丢已识别文本。
    /// </summary>
    public async Task CompleteAsync(CancellationToken cancellationToken)
    {
        _audio.Writer.TryComplete();

        try
        {
            await _audioPump.WaitAsync(TimeSpan.FromMilliseconds(_config.DrainTimeoutMs), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await Console.Error.WriteLineAsync("mosslive 上行音频未在收尾时限内发完").ConfigureAwait(false);
        }

        if (_client is not null)
        {
            await _client.EndInputAsync(cancellationToken).ConfigureAwait(false);
        }

        // 还有未定稿音频才等 Done；否则等一个在途 Done 的宽限即可，避免每次会话都白等。
        if (_chunksSinceDone > 0)
        {
            await WaitForDoneAsync(TimeSpan.FromMilliseconds(_config.DrainTimeoutMs), cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await WaitForDoneAsync(IdleGrace, cancellationToken).ConfigureAwait(false);
        }

        await StopPumpsAsync().ConfigureAwait(false);

        if (_snapshotDirty && _snapshot.Length > 0)
        {
            await _writer.WriteFinalAsync(_segmentId, _seq - 1, _snapshot, cancellationToken).ConfigureAwait(false);
            _snapshot = string.Empty;
            _snapshotDirty = false;
        }

        await Console.Error.WriteLineAsync($"mosslive 会话完成，{_turns} 段").ConfigureAwait(false);
        await _writer.WriteClosedAsync(SpeechCloseReason.Completed, cancellationToken).ConfigureAwait(false);
    }

    private async Task WaitForDoneAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            await _doneSignal.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 取消路径交给上层写 Closed。
        }
    }

    private void TrySignalDone()
    {
        // 信号量上限 1：只需唤醒一次等待方，多余的 Done 不排队。
        if (_doneSignal.CurrentCount == 0)
        {
            _doneSignal.Release();
        }
    }

    private async Task StopPumpsAsync()
    {
        try
        {
            await _pumpCts.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            await Task.WhenAll(_audioPump, _eventPump).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // 泵未在 2 s 内退出：不再等待，帧写锁保证不会写出半帧。
        }
    }

    /// <summary>取消会话：立即关闭上游并回 <c>Closed(aborted)</c>，不发任何 Final。</summary>
    public async Task AbortAsync(CancellationToken cancellationToken)
    {
        _audio.Writer.TryComplete();
        await StopPumpsAsync().ConfigureAwait(false);
        await _writer.WriteClosedAsync(SpeechCloseReason.Aborted, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await StopPumpsAsync().ConfigureAwait(false);

        if (_client is not null)
        {
            await _client.DisposeAsync().ConfigureAwait(false);
        }

        _pumpCts.Dispose();
        _doneSignal.Dispose();
    }
}
