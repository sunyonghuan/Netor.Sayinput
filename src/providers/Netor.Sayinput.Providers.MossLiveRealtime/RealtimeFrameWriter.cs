using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Netor.Sayinput.Infrastructure.Realtime;

namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// realtime 下行帧写出口（05 §3–§4）。所有下行帧集中在这里写出：
/// 1 字节类型 + 4 字节小端载荷长度 + 载荷，写侧用信号量串行化并每帧立即 flush。
/// serve 模式 stdout 只允许二进制帧，日志一律走 stderr，禁止向 stdout 写任何文本。
/// 帧头编码复用 Compile Link 共享的 <see cref="RealtimeFrameCodec"/>，不另写一份。
/// </summary>
internal sealed class RealtimeFrameWriter : IAsyncDisposable
{
    private readonly Stream _output;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private int _disposed;

    /// <summary>包装 stdout（或测试用等价流）；流的所有权归调用方，本类只写不关。</summary>
    public RealtimeFrameWriter(Stream output) => _output = output;

    /// <summary>
    /// 写出一帧原始载荷并立即 flush。载荷超过 <see cref="RealtimeFrameType.MaxFrameLength"/>
    /// 属调用方错误，由编码器直接抛异常；写侧串行化保证帧不交错。
    /// </summary>
    public async Task WriteAsync(byte type, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        var frame = RealtimeFrameCodec.Encode(type, payload.Span);

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _output.WriteAsync(frame, ct).ConfigureAwait(false);
            await _output.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// 以源生成 <see cref="JsonTypeInfo{T}"/> 序列化 JSON 载荷后写出一帧（AOT 要求：
    /// 必须传入 JsonSerializerContext 提供的 typeInfo，禁止仅传 options 走反射路径）。
    /// </summary>
    public Task WriteJsonAsync<T>(byte type, T payload, JsonTypeInfo<T> typeInfo, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, typeInfo);
        return WriteAsync(type, bytes, ct);
    }

    /// <summary>
    /// 幂等释放：正常关闭与异常路径都可能走到这里，重复调用不得抛异常。
    /// 只做最后一次 flush，不关闭底层流（stdout 生命周期归进程）。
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