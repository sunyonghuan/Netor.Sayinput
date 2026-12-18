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
/// 通过 stdin / stdout 收发二进制帧。单实例只交写一次 Open，重试必须换实例和 sessionId。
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
    private readonly CancellationTokenSource lifetimeCts = new();
    private readonly TaskCompletionSource _pumpsRegistered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Process? process;
    private Stream? _stdin;
    private Stream? _stdout;
    private Task writeLoop = Task.CompletedTask;
    private Task readLoop = Task.CompletedTask;
    private Task _stderrLoop = Task.CompletedTask;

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

    // 仅替换进程的两条流和单调时钟；流的所有权交给宿主，握手、编解码和读写泵不变。
    internal RealtimeProviderProcessHost(
        string sessionId, string providerId, Stream stdout, Stream stdin, TimeProvider? timeProvider = null)
        : this(sessionId, providerId, string.Empty, string.Empty)
    {
        _stdout = stdout ?? throw new ArgumentNullException(nameof(stdout));
        _stdin = stdin ?? throw new ArgumentNullException(nameof(stdin));
        _clock = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public bool IsStarted => _phase == SessionPhase.Active;

    /// <inheritdoc />
    public AssistantAudioDirection Direction => _direction;

    /// <inheritdoc />
    public async Task StartAsync(RealtimeSessionOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!string.Equals(options.ProviderId, providerId, StringComparison.Ordinal))
        {
            throw new ArgumentException("Provider id does not match the host.", nameof(options));
        }

        if (options.HangUpTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentException("HangUpTimeout must be positive.", nameof(options));
        }

        lock (_eventGate)
        {
            if (_phase != SessionPhase.New)
            {
                throw new InvalidOperationException("A realtime host can only start once.");
            }

            // 测试流在进入 Preparing 时接管；实际进程只从成功启动开始计时。
            if (_stdout is not null) _warmingTimestamp = _clock.GetTimestamp();
            _phase = SessionPhase.Preparing;
            _startToken = ct;
            _outputEnabled = options.OutputEnabled;
        }

        using var registration = ct.UnsafeRegister(static state =>
            ((RealtimeProviderProcessHost)state!).CheckOpening(), this);
        try
        {
            if (_phase == SessionPhase.Preparing)
            {
                byte[] open = EncodeOpen(options);
                if (_stdout is null && _phase == SessionPhase.Preparing)
                {
                    StartProvider();
                }

                BeginWarming(open);
            }
        }
        catch (Exception)
        {
            lock (_eventGate)
            {
                // 进程启动和参数编码异常可能携带配置路径、参数或嵌套诊断。
                SealEventsUnderGate(new IOException("Cannot prepare realtime provider."), abort: true);
            }
        }
        finally
        {
            _pumpsRegistered.TrySetResult();
        }

        // 启动结果只由裁决者设置。续体可能晚于 Closed，不能在此重新发布活动状态。
        try
        {
            await _opening.Task.ConfigureAwait(false);
        }
        finally
        {
            _warmingTimer?.Dispose();
            _openingTimer?.Dispose();
        }
    }

    private void StartProvider()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = entryPath,
            WorkingDirectory = Path.GetDirectoryName(entryPath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            // 即使 StreamWriter 自动刷新也不发送前导字节；协议帧直接写 BaseStream。
            StandardInputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        startInfo.ArgumentList.Add("serve");
        startInfo.ArgumentList.Add("--config");
        startInfo.ArgumentList.Add(configPath);

        var started = new Process { StartInfo = startInfo };
        process = started;
        if (!started.Start())
        {
            throw new InvalidOperationException("Failed to start the realtime provider.");
        }

        long startedAt = _clock.GetTimestamp();
        lock (_eventGate)
        {
            if (_phase != SessionPhase.Preparing) return;
            _warmingTimestamp = startedAt;
        }

        _stdin = started.StandardInput.BaseStream;
        _stdout = started.StandardOutput.BaseStream;
        _stderrLoop = Task.Run(() => DrainStderrAsync(started, lifetimeCts.Token));
    }

    private byte[] EncodeOpen(RealtimeSessionOptions options)
    {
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
        return RealtimeFrameCodec.Encode(RealtimeFrameType.SessionOpen, payloadJson);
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
            if (IsStarted || (_phase == SessionPhase.Opening && OpenFlushed.IsCompletedSuccessfully))
            {
                EnqueueInputStoppedUnderGate();
            }
        }
    }

    private void EnqueueInputStoppedUnderGate()
    {
        var payload = new InputStatePayload { SessionId = sessionId, Enabled = false };
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, RealtimeJsonContext.Default.InputStatePayload);
        var frame = new OutboundControlFrame(RealtimeFrameCodec.Encode(RealtimeFrameType.InputState, json));
        if (EnqueueControlUnderGate(frame) != ControlAdmission.Enqueued && _phase == SessionPhase.Opening)
        {
            SealEventsUnderGate(new IOException("Cannot queue InputState."), abort: true);
        }
    }

    private byte[] EncodeClose(string reason)
    {
        var payload = new SessionClosePayload { SessionId = sessionId, Reason = reason };
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, RealtimeJsonContext.Default.SessionClosePayload);
        return RealtimeFrameCodec.Encode(RealtimeFrameType.SessionClose, json);
    }

    private async Task WriteToStdinAsync(byte[] frame, CancellationToken ct)
    {
        var stdin = _stdin ?? throw new IOException("Realtime stdin is unavailable.");
        await stdin.WriteAsync(frame, ct).ConfigureAwait(false);
        await StartFlushAsync(frame, ct).ConfigureAwait(false);
    }

    // 启动前挂断不能给未来的会话遗留关闭帧。已在途时只等本次启动，不把启动错误转给挂断方。
    private async Task<bool> WaitForSessionOpenAsync(CancellationToken ct)
    {
        var phase = _phase;
        if (phase is SessionPhase.Preparing or SessionPhase.Opening)
        {
            await _opening.Task.WaitAsync(ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            ct.ThrowIfCancellationRequested();
            return IsStarted;
        }

        return phase == SessionPhase.Active;
    }

    // 已持有 stdinWriteLock。此处放行后才算在途，绝不持 _eventGate 做 I/O。
    private bool TryBeginInputWrite()
    {
        lock (_eventGate)
        {
            if (_inputPhase != InputPhase.AwaitingWrite || !CanAcceptInput)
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
