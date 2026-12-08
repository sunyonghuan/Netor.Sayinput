using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Providers.QwenRealtime;

/// <summary>
/// realtime 下行帧写出口（05 §3–§4）。所有下行帧集中在这里写出：
/// 1 字节类型 + 4 字节小端载荷长度 + 载荷，写侧用信号量串行化并每帧立即 flush。
/// stdout 只允许二进制帧，日志一律走 stderr，禁止向 stdout 写任何文本。
/// </summary>
internal sealed class RealtimeFrameWriter : IAsyncDisposable
{
    private readonly Stream _output;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private int _disposed;

    public RealtimeFrameWriter(Stream output) => _output = output;

    /// <summary>
    /// 写出一帧：类型 1 字节 + 载荷长度 UInt32 小端 4 字节 + 载荷（05 §3 头部表）。
    /// 载荷超过 <see cref="RealtimeFrameType.MaxFrameLength"/> 视为编码错误，直接拒绝。
    /// </summary>
    public async Task WriteAsync(byte type, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        if (payload.Length > RealtimeFrameType.MaxFrameLength)
        {
            throw new ArgumentException(
                $"帧载荷 {payload.Length} 字节超过上限 {RealtimeFrameType.MaxFrameLength}。", nameof(payload));
        }

        var frame = new byte[RealtimeFrameType.HeaderLength + payload.Length];
        frame[0] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(1, 4), (uint)payload.Length);
        payload.Span.CopyTo(frame.AsSpan(RealtimeFrameType.HeaderLength));

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // 整帧一次写出，信号量保证并发调用不会交叉写入半帧。
            await _output.WriteAsync(frame, ct).ConfigureAwait(false);
            await _output.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// 以源生成 <see cref="JsonTypeInfo{T}"/> 序列化载荷后写帧（05 §8）。
    /// typeInfo 必须来自 RealtimeJsonContext（Compile Link 共享），禁止运行时反射路径。
    /// </summary>
    public Task WriteJsonAsync<T>(byte type, T payload, JsonTypeInfo<T> typeInfo, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, typeInfo);
        return WriteAsync(type, bytes, ct);
    }

    /// <summary>
    /// 幂等释放：正常收尾与异常终止两条路径都可能走到这里，重复调用不得抛异常。
    /// 不关闭底层 stdout（由进程退出负责），只尽力 flush 并释放信号量。
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            await _output.FlushAsync().ConfigureAwait(false);
        }
        catch (IOException)
        {
            // 主进程已关闭管道，忽略。
        }
        finally
        {
            _lock.Release();
        }

        _lock.Dispose();
    }
}