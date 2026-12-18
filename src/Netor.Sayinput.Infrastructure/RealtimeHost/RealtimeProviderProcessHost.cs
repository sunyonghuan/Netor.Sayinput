using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Domain.Realtime;

namespace Netor.Sayinput.Infrastructure.Realtime;

/// <summary>
/// 实时会话的 Provider 适配子进程宿主（9c 批次 B4 主文件；助理模式实时双工方案 §3.2；realtime 双工协议 v1）。
/// <para>
/// 一个实例对应一个 sessionId：以 <c>serve --config &lt;config.json&gt;</c> 启动 <c>speechs/&lt;id&gt;/</c> 下的入口可执行文件，
/// 通过 stdin / stdout 收发二进制帧。本文件负责生命周期与 SessionOpen；
/// 写循环、读循环、打断、挂断与释放在分部文件（.Write.cs / .Read.cs）中实现。
/// </para>
/// <para>
/// 线程模型：<see cref="PushInput"/> 只做非阻塞入队；stdin 写入由写循环独占，控制帧经
/// <see cref="SendControlFrameAsync"/> 串行化后写入，防止与音频帧交错。
/// </para>
/// </summary>
public sealed partial class RealtimeProviderProcessHost : IRealtimeConversationSession, ISupportsToolResult
{
    private const int InputQueueCapacity = 100; // 协议 05 §5：20 ms × 100。

    // 写泵一次只取一帧。状态转移都在 _eventGate 内；采集线程只需观察终止状态。
    private enum InputPhase { Open, AwaitingWrite, Stopped }
    private volatile InputPhase _inputPhase;
    private readonly Channel<byte[]> audioQueue;
    private readonly string sessionId;
    private readonly string providerId;
    private readonly string entryPath;
    private readonly string configPath;
    private readonly SemaphoreSlim stdinWriteLock = new(1, 1);
    private readonly SemaphoreSlim stateLock = new(1, 1);
    private Process? process;
    private Task writeLoop = Task.CompletedTask;
    private Task readLoop = Task.CompletedTask;
    private CancellationTokenSource? lifetimeCts;
    private int _started;

    // 子进程 stderr 尾部：协议错误时它直接退出码 3 且不发 Failed/Closed，真实原因只在这里。
    private readonly System.Text.StringBuilder _stderrTail = new();
    private readonly object _stderrGate = new();
    private const int StderrTailMax = 512;

    /// <summary>内部构造：由 <see cref="Factory"/> 解析入口与配置路径后调用。</summary>
    internal RealtimeProviderProcessHost(
        string sessionId,
        string providerId,
        string entryPath,
        string configPath)
    {
        this.sessionId = sessionId;
        this.providerId = providerId;
        this.entryPath = entryPath;
        this.configPath = configPath;
        // 由通道报告实际淘汰的帧，避免检查 Count 后写泵并发取帧造成重复计数。
        audioQueue = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(InputQueueCapacity) { FullMode = BoundedChannelFullMode.DropOldest },
            _ => Interlocked.Increment(ref droppedInput));
    }

    /// <inheritdoc />
    public bool IsStarted => Volatile.Read(ref _started) != 0;

    /// <inheritdoc />
    public AssistantAudioDirection Direction => AssistantAudioDirection.Duplex;



    /// <inheritdoc />
    public async Task StartAsync(RealtimeSessionOptions options, CancellationToken ct)
    {
        // 1. 重复启动属于调用方错误。
        if (IsStarted)
        {
            throw new InvalidOperationException($"实时会话 {sessionId} 已启动");
        }

        // 2. 参数校验：providerId 必须与本实例一致；挂断超时必须为正。
        ArgumentNullException.ThrowIfNull(options);
        if (!string.Equals(options.ProviderId, providerId, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"options.ProviderId「{options.ProviderId}」与宿主的 providerId「{providerId}」不一致", nameof(options));
        }

        if (options.HangUpTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentException("HangUpTimeout 必须大于 0", nameof(options));
        }

        await stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsStarted)
            {
                throw new InvalidOperationException($"实时会话 {sessionId} 已启动");
            }

            // 3. 构造子进程启动信息。
            var startInfo = new ProcessStartInfo
            {
                FileName = entryPath,
                WorkingDirectory = Path.GetDirectoryName(entryPath)!,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            // 4. 参数：serve --config <config.json>
            startInfo.ArgumentList.Add("serve");
            startInfo.ArgumentList.Add("--config");
            startInfo.ArgumentList.Add(configPath);

            // 5. 启动子进程与读循环。
            lock (_eventGate)
            {
                ThrowIfSessionEndedUnderGate();
            }

            var started = new Process { StartInfo = startInfo };
            if (!started.Start())
            {
                throw new InvalidOperationException($"无法启动供应商进程：{entryPath}");
            }

            process = started;
            lifetimeCts = new CancellationTokenSource();
            _ = Task.Run(() => DrainStderrAsync(started), CancellationToken.None);
            readLoop = ReadLoopAsync(lifetimeCts.Token);

            // 6. 组装 SessionOpen 载荷。
            var tools = new List<RealtimeToolPayload>(options.Tools.Count);
            foreach (var tool in options.Tools)
            {
                tools.Add(new RealtimeToolPayload
                {
                    Name = tool.Name,
                    Description = tool.Description,
                    Parameters = ParseParameters(tool.ParametersJson, tool.Name),
                });
            }

            var payload = new SessionOpenPayload
            {
                ProtocolVersion = RealtimeFrameType.ProtocolVersion,
                SessionId = sessionId,
                VoiceId = string.IsNullOrEmpty(options.VoiceId) ? null : options.VoiceId,
                OutputEnabled = options.OutputEnabled,
                Instructions = null,
                Tools = tools,
            };
            var payloadJson = JsonSerializer.SerializeToUtf8Bytes(payload, RealtimeJsonContext.Default.SessionOpenPayload);

            // 7. 发送 SessionOpen（0x10）。
            await SendControlFrameAsync(RealtimeFrameType.SessionOpen, payloadJson, ct).ConfigureAwait(false);

            // 8. 0x10 刷新成功后才启动写泵。登记写泵、补排停送与开放控制入口共用一个临界区。
            var writer = WriteLoopAsync(lifetimeCts.Token);
            lock (_eventGate)
            {
                writeLoop = writer;
                ThrowIfSessionEndedUnderGate();
                if (_inputPhase == InputPhase.Stopped && EnqueueInputStoppedUnderGate() != ControlAdmission.Enqueued)
                {
                    throw new IOException($"实时会话 {sessionId} 无法排入输入关闭通知");
                }

                Volatile.Write(ref _started, 1);
            }
        }
        finally
        {
            stateLock.Release();
        }
    }

    private void ThrowIfSessionEndedUnderGate()
    {
        if (_disposed || _revocation is not null || BusinessRevoked.IsCancellationRequested)
        {
            throw new InvalidOperationException($"实时会话 {sessionId} 已结束");
        }
    }

    /// <inheritdoc />
    public void PushInput(ReadOnlySpan<float> samples, int sampleRate) => EnqueueInput(samples, sampleRate);

    /// <summary>永久停止本宿主的 PCM 输入。只排入输入关闭通知，不等待 stdin，也不结束会话。</summary>
    public void StopInput()
    {
        // Stopped 永久锁存。与启动发布互斥：先停由启动方补排，后停由本次排入，重复调用不再发送。
        lock (_eventGate)
        {
            if (_inputPhase == InputPhase.Stopped)
            {
                return;
            }

            int dropped = _inputPhase == InputPhase.AwaitingWrite ? 1 : 0;
            _inputPhase = InputPhase.Stopped;
            lock (pcmBufferLock)
            {
                // 让正在转换的最后一帧归入本次清理；不足一帧的残余不补发。
                pcmBufferLength = 0;
                Array.Clear(pcmBuffer);
                audioQueue.Writer.TryComplete();
            }

            while (audioQueue.Reader.TryRead(out _))
            {
                dropped++;
            }

            Interlocked.Add(ref droppedInput, dropped);
            if (IsStarted)
            {
                _ = EnqueueInputStoppedUnderGate();
            }
        }
    }

    private ControlAdmission EnqueueInputStoppedUnderGate()
    {
        var payload = new InputStatePayload { SessionId = sessionId, Enabled = false };
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, RealtimeJsonContext.Default.InputStatePayload);
        return EnqueueControlUnderGate(new OutboundControlFrame(RealtimeFrameCodec.Encode(RealtimeFrameType.InputState, json)));
    }

    // 挂断只等已经在途的启动；尚未启动时立即返回 false，不能给将来的会话遗留关闭帧。
    private async Task<bool> WaitForSessionOpenAsync(CancellationToken ct)
    {
        if (IsStarted)
        {
            return true;
        }

        await stateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return IsStarted;
        }
        finally
        {
            stateLock.Release();
        }
    }

    // 已持有 stdinWriteLock。此处放行后才算在途，绝不持 _eventGate 做 I/O。
    private bool TryBeginInputWrite()
    {
        lock (_eventGate)
        {
            if (_inputPhase != InputPhase.AwaitingWrite || _revocation is not null)
            {
                return false;
            }

            _inputPhase = InputPhase.Open;
            return true;
        }
    }

    /// <inheritdoc />
    public Task InterruptOutputAsync(CancellationToken ct) => InterruptOutputCoreAsync(ct);

    /// <inheritdoc />
    public Task HangUpAsync(CancellationToken ct) => HangUpCoreAsync(ct);

    /// <inheritdoc />
    public IAsyncEnumerable<RealtimeEvent> ReadAsync(CancellationToken ct) => ReadEventsAsync(ct);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => DisposeCoreAsync();

    /// <summary>
    /// 向 Provider stdin 写入一个控制帧：编码后经 <see cref="stdinWriteLock"/> 串行化写入并刷新，
    /// 防止控制帧与写循环发出的音频帧交错。
    /// </summary>
    /// <param name="type">帧类型（05 §4 上行号段）。</param>
    /// <param name="payloadJsonUtf8">载荷的 UTF-8 JSON 字节。</param>
    /// <param name="ct">取消令牌。</param>
    private async Task SendControlFrameAsync(byte type, byte[] payloadJsonUtf8, CancellationToken ct)
    {
        var target = process ?? throw new InvalidOperationException($"实时会话 {sessionId} 尚未启动 Provider 进程");
        var frame = RealtimeFrameCodec.Encode(type, payloadJsonUtf8);

        await stdinWriteLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // 排队等待写锁时，读端可能已经关闭或释放了本会话。
            BusinessRevoked.ThrowIfCancellationRequested();
            await target.StandardInput.BaseStream.WriteAsync(frame, ct).ConfigureAwait(false);
            await target.StandardInput.BaseStream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            stdinWriteLock.Release();
        }
    }

    /// <summary>
    /// 把工具描述中的 JSON Schema 文本解析为 <see cref="JsonElement"/>；必须是 JSON 对象，否则视为调用方错误。
    /// </summary>
    private static JsonElement ParseParameters(string parametersJson, string toolName)
    {
        if (string.IsNullOrWhiteSpace(parametersJson))
        {
            return JsonDocument.Parse("{}").RootElement.Clone();
        }

        using var document = JsonDocument.Parse(parametersJson);
        var root = document.RootElement.Clone();
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"工具「{toolName}」的 ParametersJson 必须是 JSON 对象", nameof(parametersJson));
        }

        return root;
    }


    // —— 分部方法：声明在本文件，实现在 .Write.cs / .Read.cs ——

    /// <summary>非阻塞入队一段采集音频（由 .Write.cs 实现）。</summary>
    partial void EnqueueInput(ReadOnlySpan<float> samples, int sampleRate);

    /// <summary>发送 InterruptOutput 并作废当前回复状态（由 .Write.cs 实现）。</summary>
    private partial Task InterruptOutputCoreAsync(CancellationToken ct);

    /// <summary>会话收尾：发送 SessionClose 并等待 Provider 关闭（由 .Write.cs 实现）。</summary>
    private partial Task HangUpCoreAsync(CancellationToken ct);

    /// <summary>下行事件流（由 .Read.cs 实现）。</summary>
    private partial IAsyncEnumerable<RealtimeEvent> ReadEventsAsync(CancellationToken ct);

    /// <summary>释放进程、令牌与信号量（由 .Read.cs / .Write.cs 实现）。</summary>
    private partial ValueTask DisposeCoreAsync();
    /// <summary>
    /// 实时会话宿主工厂：实现 <see cref="IRealtimeConversationSessionFactory"/>，
    /// 按 providerId 从 <see cref="IProviderRegistry"/> 取描述符并解析当前平台的入口。
    /// </summary>
    public sealed class Factory : IRealtimeConversationSessionFactory
    {
        private readonly IProviderRegistry registry;
        private readonly IProviderConfigStore configStore;

        /// <param name="registry">供应商注册表。</param>
        /// <param name="configStore">供应商配置存储；配置文件位于用户数据目录，不在 manifest 所在目录。</param>
        public Factory(IProviderRegistry registry, IProviderConfigStore configStore)
        {
            this.registry = registry;
            this.configStore = configStore;
        }

        /// <inheritdoc />
        public IRealtimeConversationSession Create(string sessionId, string providerId)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
            ArgumentException.ThrowIfNullOrWhiteSpace(providerId);

            // 按 id 在扫描结果中查找（不按槽位取活动项：调用方已选定具体供应商）。
            var descriptor = registry.Providers
                .FirstOrDefault(p => string.Equals(p.Descriptor.Id, providerId, StringComparison.Ordinal))?.Descriptor
                ?? throw new InvalidOperationException($"未找到实时语音供应商「{providerId}」");

            var rid = ProviderRuntimeId.Current
                ?? throw new PlatformNotSupportedException("当前系统不在支持的目标平台内");

            var entry = descriptor.ResolveEntryPath(rid)
                ?? throw new InvalidOperationException($"供应商「{providerId}」未提供 {rid} 的入口可执行文件");

            // 配置文件在用户数据目录的 providers/<id>/ 下（与 CLI 命令、设置页读写同一路径），
            // 不在 manifest 所在的 speechs/<id>/ 目录——此前按后者拼接会找不到配置，子进程以退出码 3 终止。
            var config = configStore.GetConfigPath(descriptor);
            return new RealtimeProviderProcessHost(sessionId, providerId, entry, config);
        }
    }
}
