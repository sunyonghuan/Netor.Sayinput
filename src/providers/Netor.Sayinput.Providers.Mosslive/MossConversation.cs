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
    /// <summary>
    /// 上行音频缓冲：512 帧 ≈ 20 s。主进程不是按实时节奏推流，而是把整段已录好的音频
    /// 一次性灌进来，一段最长 <c>audio.maxSegmentSeconds</c>（默认 15 s ≈ 375 帧）。
    /// 容量按 250 帧（10 s）留会被灌满，<see cref="BoundedChannelFullMode.DropWrite"/> 就静默
    /// 丢掉中间 5 s 音频——句子被腰斩。按 512 帧留足一段加余量。
    /// </summary>
    private const int AudioCapacity = 512;

    /// <summary>
    /// 收尾补静音帧数（20 × 40 ms = 800 ms）。末句最后一个音素常落在服务端判句的边界外，
    /// 发完音频就直接关麦克风会把句尾截掉：实测「请在倒计时结束后开始说话」被截成「请在倒」。
    /// 补一小段静音再关输入，服务端才把这一轮判完整。
    /// </summary>
    /// <remarks>
    /// 这个值必须大于服务端 VAD 的判句静音阈值，否则补了也判不出句尾，收尾只能靠预算耗尽后用快照兜底。
    /// 主进程自己的 <c>SileroVoiceActivity</c> 取 <c>MinSilenceDuration = 0.5f</c>，同一个模型在服务端也是同一量级，
    /// 因此早先的 320 ms 在「音频末尾本来就是语音、没有自带尾静音」时不够：实测 2.40 s 的一段话
    /// 补 0/320 ms 都会一直等不到 <c>Done</c>（耗尽 4.9 s 预算后只落「正在启动」），
    /// 补 520 ms 起才稳定拿到「正在启动中，加载模型。」。取 800 ms 留余量。
    /// </remarks>
    private const int TailSilenceFrames = 20;

    /// <summary>
    /// 全部轮次都拿到终稿后，再等多久确认上游不会又开一轮。
    /// 7.78 s 的一段话服务端会自己切成两轮，两个 <c>Done</c> 之间实测间隔 0.03～4 s，
    /// 所以不能只看「有过 Done」就收工；但也不能一直等，用这个安静窗口收口。
    /// 实测 400 ms 会把第二轮弄丢，800 ms 能稳定拿到两句。
    /// </summary>
    private static readonly TimeSpan IdleGrace = TimeSpan.FromMilliseconds(800);

    /// <summary>收尾总预算上限：最长 15 s 的一段音频也能等到全量终稿，但不会无限挂。</summary>
    private const int MaxSettleBudgetMs = 20_000;

    /// <summary>收尾时还有轮次未拿到终稿的单次等待切片，到点重算一次状态。</summary>
    private const int PendingDoneSliceMs = 1000;

    /// <summary>一帧 PCM（1280 B = 640 样本 @ 16 kHz）对应的毫秒数。</summary>
    private const int MsPerFrame = SpeechFrameType.AudioChunkBytes / sizeof(short) * 1000 / SessionAudioDescriptor.SampleRateValue;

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

    /// <summary>每次收到 <c>Done</c> 释放一格，收尾等待方据此醒来重新判定是否已安静。</summary>
    private readonly SemaphoreSlim _doneSignal = new(0, 1);

    private readonly CancellationTokenSource _pumpCts = new();

    private MossLiveClient? _client;

    private Task _audioPump = Task.CompletedTask;
    private Task _eventPump = Task.CompletedTask;

    private int _segmentId;
    private int _seq;
    private string _snapshot = string.Empty;
    private bool _snapshotDirty;

    /// <summary>已上送的真实音频帧数（不含收尾静音）。为 0 时服务端不会回任何转写。</summary>
    private int _audioFrames;

    /// <summary>服务端自报的语音轮数（<c>input.speech.started</c>）。</summary>
    private int _speechStarts;

    /// <summary>已收到的 <c>Done</c> 数。</summary>
    private int _doneCount;

    /// <summary>最近一次收到与转写相关的事件时间戳（<see cref="Environment.TickCount64"/>）。</summary>
    private long _lastUpstreamTicks = Environment.TickCount64;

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
            Interlocked.Increment(ref _audioFrames);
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

            case MossEventKind.SpeechStarted:
                // 服务端自己报了一轮开始：收尾时据此判断还有多少轮没等到终稿。
                Interlocked.Increment(ref _speechStarts);
                Interlocked.Exchange(ref _lastUpstreamTicks, Environment.TickCount64);
                return;

            case MossEventKind.SpeechStopped:
                Interlocked.Exchange(ref _lastUpstreamTicks, Environment.TickCount64);
                return;

            case MossEventKind.Revised:
                // 修订无法回撤已下发的终稿：主进程收到 Closed 后即结束本会话，已落缓冲的字改不了。
                //
                // 注意（2026-12-06 实测修正）：一个 VAD 段内**可能发出多条 Final**。上游会把长音频
                // 自己切成多轮，每轮一个 Done，本类按 Done 逐条下发并递增 segmentId，
                // 并非原先注释所称「一段只发一次 Final」。契约以「每段（segmentId）一次」为准，
                // 主进程按 segmentId 累积拼接，用户所见文本完整（实测 6.44 s 样本得到 seg 0/1 两条，
                // 拼接后与原文一致）。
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
        Interlocked.Exchange(ref _lastUpstreamTicks, Environment.TickCount64);
        await _writer.WritePartialAsync(_segmentId, _seq, text, cancellationToken).ConfigureAwait(false);
        _seq++;
    }

    private async Task OnDoneAsync(string text, CancellationToken cancellationToken)
    {
        var final = text.Length > 0 ? text : _snapshot;
        _snapshot = string.Empty;
        _snapshotDirty = false;
        Interlocked.Exchange(ref _lastUpstreamTicks, Environment.TickCount64);

        if (final.Length > 0)
        {
            // seq 为该段最后一个已发 Partial 的序号；未发过为 -1（03 §5.6）。
            await _writer.WriteFinalAsync(_segmentId, _seq - 1, final, cancellationToken).ConfigureAwait(false);
            _turns++;
        }

        _segmentId++;
        _seq = 0;
        Interlocked.Increment(ref _doneCount);
        TrySignalDone();
    }

    /// <summary>
    /// 收尾：等上行音频发完 → 等末轮 <c>Done</c> → 关麦克风 → 停泵 → 补发未定稿快照
    /// → <c>Closed(completed)</c>。上游不给终稿时用最后快照兜底，绝不丢已识别文本。
    /// </summary>
    /// <remarks>
    /// **必须先等 <c>Done</c> 再关麦克风**。主进程上送的是整段已采好的音频，一次性灌完、
    /// 比实时快得多；服务端按自己节奏解码。音频一送完就 <c>mic_state=false</c>，
    /// 等于在服务端还没解到句尾时下令收工：实测「请在倒计时结束后开始说话」
    /// 被截成「请在倒」，「模型ID必须是」被截成「模型ID必须是。」。
    /// 先补静音、等它自己判出 <c>Done</c>，再关麦克风，文本才完整。
    /// </remarks>
    public async Task CompleteAsync(CancellationToken cancellationToken)
    {
        // 先排队尾静音帧再关通道：必须走上行音频泵，才能保证静音一定落在所有语音帧之后。
        // 直接往 socket 写会与尚未发完的音频泵抢写，顺序不保证。
        EnqueueTailSilence();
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

        // 等到「至少一个 Done 且上游已安静」再关麦克风。
        // 只看第一个 Done 会在长句的前半分完稿时就收工，后半句直接丢掉；
        // 反过来说，一段里只有一轮时安静满 IdleGrace 就马上返回，不会白等满 drainTimeoutMs。
        await WaitForSettledAsync(cancellationToken).ConfigureAwait(false);

        if (_client is not null)
        {
            await _client.EndInputAsync(cancellationToken).ConfigureAwait(false);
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

    /// <summary>
    /// 等到上游真的不再有下文：服务端自报的每一轮（<c>input.speech.started</c>）都已拿到
    /// <c>Done</c>，且上游已安静 <see cref="IdleGrace"/> 以上。
    /// </summary>
    /// <remarks>
    /// 只数「有没有过 Done」不行：7.78 s 的一段话服务端会自己切成两轮，第二个 <c>Done</c>
    /// 比第一个晚 0.6~4 s；早一步关麦克风就把后半句整个丢掉，这正是「只转出半句话」的成因。
    /// 也无法靠固定超时猜：间隔取决于音频内容，实测同一句两次跑分别是 0.64 s 和 4 s。
    /// 所以以服务端自己报的轮数为基础判定，再加上「安静了才算真的完了」的宽容，
    /// 并用 <see cref="MaxSettleBudgetMs"/> 封顶避免上游一直不吭声时挂死。
    /// </remarks>
    private async Task WaitForSettledAsync(CancellationToken cancellationToken)
    {
        var audioMs = (long)Volatile.Read(ref _audioFrames) * MsPerFrame;

        // 服务端没报任何轮次时（例如音频太短它一个 started 都不发）至少给 drainTimeoutMs；
        // 音频越长，它需要的时间也越长，按已上送时长放宽，但不得超预算上限。
        var noRoundBudget = Math.Min(
            Math.Max(_config.DrainTimeoutMs, (int)Math.Min(audioMs, MaxSettleBudgetMs)),
            MaxSettleBudgetMs);
        var budget = Math.Min(_config.DrainTimeoutMs + audioMs, MaxSettleBudgetMs);
        var startedTicks = Environment.TickCount64;
        var deadline = startedTicks + budget;

        while (true)
        {
            var now = Environment.TickCount64;
            var remaining = deadline - now;
            if (remaining <= 0)
            {
                await Console.Error.WriteLineAsync("mosslive 收尾未在时限内定稿，用快照收尾").ConfigureAwait(false);
                return;
            }

            var elapsed = now - startedTicks;
            var idle = now - Interlocked.Read(ref _lastUpstreamTicks);
            var starts = Volatile.Read(ref _speechStarts);
            var dones = Volatile.Read(ref _doneCount);

            // 已报的轮次全部拿到终稿，且安静够了才算真的完了。
            if (dones >= starts && dones > 0 && idle >= (long)IdleGrace.TotalMilliseconds)
            {
                return;
            }

            // 还有轮次没拿到终稿（dones < starts）：这是确定性的欠缺，不能按安静时长收手，
            // 必须继续等下一个 Done，最多等到总预算。按安静时长收手正是「后半句丢了」的直接原因。
            // 全部终稿已到、只是不确定上游会不会再开一轮：再等一个安静窗口即可。
            // 一轮都没报：等到 noRoundBudget，到点说明服务端确实没解出东西。
            var wait = dones < starts
                ? Math.Min(remaining, PendingDoneSliceMs)
                : dones > 0
                    ? Math.Min(remaining, (long)IdleGrace.TotalMilliseconds - idle)
                    : Math.Min(remaining, noRoundBudget - elapsed);

            if (wait <= 0)
            {
                await Console.Error.WriteLineAsync(
                    $"mosslive 收尾未定稿（轮次 {starts}，终稿 {dones}），用快照收尾").ConfigureAwait(false);
                return;
            }

            await WaitForDoneAsync(TimeSpan.FromMilliseconds(wait), cancellationToken)
                .ConfigureAwait(false);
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

    private async Task WaitForDoneAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        // 先抽掉陈旧信号：之前几轮已经定完稿的 Done 会留在这里，
        // 直接 WaitAsync 会立即返回，等于没等——末句终稿就白丢了。
        while (_doneSignal.Wait(0))
        {
        }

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
