using System.Threading.Channels;
using Netor.Sayinput.Domain.Speech;

namespace Netor.Sayinput.Providers.QianwenAsr;

/// <summary>
/// 一次转写会话：把 <c>SessionStart</c>…<c>SessionEnd</c> 之间的上行音频转成
/// <c>Partial</c> / <c>Final</c> 帧。上游是 Qwen-Audio-ASR-Message，按句（<c>sentence_id</c>）
/// 回传快照与终稿，服务端不返回音频。
/// </summary>
/// <remarks>
/// 会话内部状态（段号、快照、序号）只由事件泵写；<see cref="CompleteAsync"/> 先停泵再收尾，
/// 因此不存在多写者竞争，无需加锁（03 §9 硬性约定 6：读写各自独立任务，不持锁跨等待）。
/// </remarks>
internal sealed class QianwenConversation : IAsyncDisposable
{
    /// <summary>
    /// 上行音频缓冲：512 帧 ≈ 20 s。主进程不是按实时节奏推流，而是把整段已录好的音频
    /// 一次性灌进来，一段最长 <c>audio.maxSegmentSeconds</c>（默认 15 s ≈ 375 帧）。
    /// 容量按 250 帧（10 s）留会被灌满，<see cref="BoundedChannelFullMode.DropWrite"/> 就静默
    /// 丢掉中间 5 s 音频——句子被腰斩。按 512 帧留足一段加余量。
    /// </summary>
    private const int AudioCapacity = 512;

    /// <summary>
    /// 收尾补静音帧数（20 × 40 ms = 800 ms）。末句最后一个音素常落在服务端判句的边界外，
    /// 发完音频就直接 finish-task 会把句尾截掉。补一小段静音再收尾，
    /// 服务端才把这一轮判完整（与 mosslive 的实测结论一致，服务端 VAD 同一量级）。
    /// </summary>
    private const int TailSilenceFrames = 20;

    /// <summary>收尾总预算上限：最长 15 s 的一段音频也能等到全量终稿，但不会无限挂。</summary>
    private const int MaxSettleBudgetMs = 20_000;

    /// <summary>一帧 PCM（1280 B = 640 样本 @ 16 kHz）对应的毫秒数。</summary>
    private const int MsPerFrame =
        SpeechFrameType.AudioChunkBytes / sizeof(short) * 1000 / SessionAudioDescriptor.SampleRateValue;

    private readonly QianwenConfig _config;
    private readonly QianwenFrameWriter _writer;
    private readonly IReadOnlyList<string>? _hotwords;

    private readonly Channel<ReadOnlyMemory<byte>> _audio = Channel.CreateBounded<ReadOnlyMemory<byte>>(
        new BoundedChannelOptions(AudioCapacity)
        {
            // 满时丢新帧而不是阻塞读取循环：绝不因为上游慢而卡住 stdin（03 §8）。
            // 取「丢新」而非「丢旧」是为保持已排队音频的时间连续性，便于定位接入问题。
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
            SingleWriter = true,
        });

    /// <summary>收到 <c>task-finished</c> 时释放，收尾等待方据此立刻收口。</summary>
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly CancellationTokenSource _pumpCts = new();

    private QianwenAsrClient? _client;

    private Task _audioPump = Task.CompletedTask;
    private Task _eventPump = Task.CompletedTask;

    /// <summary>每句已发生成的 Partial 条数，Final 用「最后一条序号」回填。</summary>
    private readonly Dictionary<int, int> _seqBySentence = [];

    private int _snapshotSegment = -1;
    private string _snapshot = string.Empty;
    private bool _snapshotDirty;

    /// <summary>已上送的真实音频帧数（不含收尾静音）。为 0 时服务端不会回任何转写。</summary>
    private int _audioFrames;

    private int _turns;

    public QianwenConversation(QianwenConfig config, QianwenFrameWriter writer, IReadOnlyList<string>? hotwords)
    {
        _config = config;
        _writer = writer;
        _hotwords = hotwords;
    }

    /// <summary>
    /// 建连并下发 <c>Ready</c>。失败时已自行下发 <c>Failed</c> 与 <c>Closed</c>，返回 false。
    /// 主进程在收到 <c>Ready</c> 之前不会发送音频（03 §5.4）。
    /// </summary>
    public async Task<bool> OpenAsync(string sessionId, CancellationToken cancellationToken)
    {
        var client = new QianwenAsrClient();
        _client = client;

        try
        {
            await client.ConnectAsync(_config, _hotwords, cancellationToken).ConfigureAwait(false);
        }
        catch (QianwenUpstreamException ex)
        {
            await Console.Error.WriteLineAsync($"qianwen-asr 建连失败（{ex.Code}）：{ex.Message}").ConfigureAwait(false);
            await _writer.WriteFailedAsync(ex.Code, ex.Message, cancellationToken).ConfigureAwait(false);
            await _writer.WriteClosedAsync(SpeechCloseReason.Failed, cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (System.Net.WebSockets.WebSocketException ex)
        {
            await Console.Error.WriteLineAsync($"qianwen-asr 建连中断：{ex.Message}").ConfigureAwait(false);
            await _writer.WriteFailedAsync(SpeechErrorCode.ProviderConnectFailed, "无法连接语音服务", cancellationToken)
                .ConfigureAwait(false);
            await _writer.WriteClosedAsync(SpeechCloseReason.Failed, cancellationToken).ConfigureAwait(false);
            return false;
        }

        await _writer.WriteReadyAsync(sessionId, _config.Model, cancellationToken).ConfigureAwait(false);

        _audioPump = Task.Run(() => PumpAudioAsync(client, _pumpCts.Token), CancellationToken.None);
        _eventPump = Task.Run(() => PumpEventsAsync(client, _pumpCts.Token), CancellationToken.None);
        return true;
    }

    /// <summary>入队一帧音频。满时计丢帧；不阻塞调用方（03 §8）。</summary>
    public void Enqueue(ReadOnlyMemory<byte> chunk)
    {
        if (_audio.Writer.TryWrite(chunk))
        {
            Interlocked.Increment(ref _audioFrames);
        }
        else
        {
            _writer.CountDropped();
        }
    }

    private async Task PumpAudioAsync(QianwenAsrClient client, CancellationToken cancellationToken)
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
        catch (Exception ex) when (ex
            is System.Net.WebSockets.WebSocketException
            or ObjectDisposedException
            or QianwenUpstreamException)
        {
            await Console.Error.WriteLineAsync("qianwen-asr 上行音频中断：" + ex.Message).ConfigureAwait(false);
        }
    }

    /// <summary>把上游事件翻成下行帧。</summary>
    private async Task PumpEventsAsync(QianwenAsrClient client, CancellationToken cancellationToken)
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

    private async Task OnUpstreamAsync(QianwenEvent upstream, CancellationToken cancellationToken)
    {
        switch (upstream.Kind)
        {
            case QianwenEventKind.Partial:
                await OnPartialAsync(upstream.SegmentId, upstream.Text, cancellationToken).ConfigureAwait(false);
                return;

            case QianwenEventKind.Final:
                await OnFinalAsync(upstream.SegmentId, upstream.Text, cancellationToken).ConfigureAwait(false);
                return;

            case QianwenEventKind.Finished:
                _finished.TrySetResult();
                return;

            case QianwenEventKind.Error:
                // 用 ProviderConfigInvalid 而不是 UpstreamClosed：实测这类错误只有一个来源——
                // 模型 ID 或识别参数不被服务端接受（例如把 OpenAI Realtime 协议的模型配到本接口），
                // 让用户去查网络或重试永远查不出来。
                await _writer.WriteFailedAsync(
                    SpeechErrorCode.ProviderConfigInvalid,
                    string.IsNullOrWhiteSpace(upstream.Text) ? "语音服务不接受本次识别请求" : upstream.Text,
                    cancellationToken).ConfigureAwait(false);

                // 已经确认这轮不可能再有文本，立即取消收尾等待：
                // 不置位就要空转到 WaitForFinishedAsync 的预算上限，用户干等二十多秒才看到提示。
                _finished.TrySetResult();
                return;

            case QianwenEventKind.Disconnected:
                _finished.TrySetResult();
                return;
        }
    }

    /// <summary>快照语义（manifest 声明 <c>snapshot</c>）：<c>text</c> 即该句到目前为止的完整文本。</summary>
    private async Task OnPartialAsync(int segmentId, string text, CancellationToken cancellationToken)
    {
        if (text.Length == 0)
        {
            return;
        }

        _snapshot = text;
        _snapshotSegment = segmentId;
        _snapshotDirty = true;

        var seq = NextSeq(segmentId);
        await _writer.WritePartialAsync(segmentId, seq, text, cancellationToken).ConfigureAwait(false);
    }

    private async Task OnFinalAsync(int segmentId, string text, CancellationToken cancellationToken)
    {
        // 服务端偶发只给 sentence_end 不给 text：用该句最后一个快照兜底，绝不丢已识别文本。
        var final = text.Length > 0
            ? text
            : _snapshotDirty && _snapshotSegment == segmentId ? _snapshot : string.Empty;

        // seq 为该句最后一个已发 Partial 的序号；未发过为 -1（03 §5.6）。
        var lastSeq = _seqBySentence.TryGetValue(segmentId, out var next) ? next - 1 : -1;

        if (final.Length > 0)
        {
            await _writer.WriteFinalAsync(segmentId, lastSeq, final, cancellationToken).ConfigureAwait(false);
            _turns++;
        }

        _seqBySentence.Remove(segmentId);

        if (_snapshotSegment == segmentId)
        {
            _snapshot = string.Empty;
            _snapshotDirty = false;
        }
    }

    private int NextSeq(int segmentId)
    {
        var seq = _seqBySentence.TryGetValue(segmentId, out var next) ? next : 0;
        _seqBySentence[segmentId] = seq + 1;
        return seq;
    }

    /// <summary>
    /// 收尾：等上行音频发完 → 补尾静音 → <c>finish-task</c> → 等 <c>task-finished</c>
    /// → 停泵 → 补发未定稿快照 → <c>Closed(completed)</c>。
    /// </summary>
    /// <remarks>
    /// <c>task-finished</c> 是服务端的确定性收尾信号：它之前的所有 <c>result-generated</c>
    /// 都在同一条有序通道里先处理完，因此收到即表示文本已全。上游不给该事件时按预算兜底，
    /// 用最后快照收尾，绝不丢已识别文本。
    /// </remarks>
    public async Task CompleteAsync(CancellationToken cancellationToken)
    {
        // 先排队尾静音帧再关通道：必须走上行音频泵，才能保证静音一定落在所有语音帧之后。
        EnqueueTailSilence();
        _audio.Writer.TryComplete();

        var audioMs = (long)Volatile.Read(ref _audioFrames) * MsPerFrame;

        try
        {
            await _audioPump.WaitAsync(TimeSpan.FromMilliseconds(_config.DrainTimeoutMs), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await Console.Error.WriteLineAsync("qianwen-asr 上行音频未在收尾时限内发完").ConfigureAwait(false);
        }

        if (_client is not null)
        {
            await _client.FinishAsync(cancellationToken).ConfigureAwait(false);
        }

        await WaitForFinishedAsync(audioMs, cancellationToken).ConfigureAwait(false);
        await StopPumpsAsync().ConfigureAwait(false);

        if (_snapshotDirty && _snapshot.Length > 0 && _snapshotSegment >= 0)
        {
            var lastSeq = _seqBySentence.TryGetValue(_snapshotSegment, out var next) ? next - 1 : -1;
            await _writer.WriteFinalAsync(_snapshotSegment, lastSeq, _snapshot, cancellationToken)
                .ConfigureAwait(false);
            _snapshot = string.Empty;
            _snapshotDirty = false;
        }

        await Console.Error.WriteLineAsync($"qianwen-asr 会话完成，{_turns} 句").ConfigureAwait(false);
        await _writer.WriteClosedAsync(SpeechCloseReason.Completed, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>等 <c>task-finished</c>；音频越长服务端判完越慢，按已上送时长放宽但不超过预算上限。</summary>
    private async Task WaitForFinishedAsync(long audioMs, CancellationToken cancellationToken)
    {
        var budget = Math.Min(_config.DrainTimeoutMs + audioMs, MaxSettleBudgetMs);

        try
        {
            await _finished.Task.WaitAsync(TimeSpan.FromMilliseconds(budget), cancellationToken)
                .ConfigureAwait(false);
            return;
        }
        catch (TimeoutException)
        {
            await Console.Error.WriteLineAsync("qianwen-asr 收尾未在时限内收到 task-finished，用快照收尾")
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 取消路径交给上层写 Closed。
        }
    }

    /// <summary>
    /// 排队尾静音：理由见 <see cref="TailSilenceFrames"/>。必须走上行音频泵，
    /// 才能保证静音一定落在所有语音帧之后；直接写 socket 会与尚未发完的音频抢写。
    /// 通道已满时静音入不了队，此时宁可漏掉这点静音也不阻塞收尾。
    /// </summary>
    private void EnqueueTailSilence()
    {
        var silence = new byte[SpeechFrameType.AudioChunkBytes];

        for (var i = 0; i < TailSilenceFrames; i++)
        {
            if (!_audio.Writer.TryWrite(silence))
            {
                return;
            }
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
    }
}
