namespace Netor.Sayinput.Infrastructure.Realtime;

/// <summary>
/// 跳过 stdin 开头可能出现的 UTF-8 BOM（EF BB BF）。
/// </summary>
/// <remarks>
/// 主程序的 <c>Process.StandardInput</c> 按控制台输入编码构造 <see cref="System.IO.StreamWriter"/>；
/// 该编码带 BOM 时，首次写入会先输出 3 字节 BOM，污染二进制帧头，使子进程以协议错误（退出码 3）终止。
/// 供应商子进程在读循环开始前调用本方法即可免疫。
/// </remarks>
public static class StdinBomStripper
{
    /// <summary>若流开头恰好是 UTF-8 BOM 则消费掉，否则把已读字节放回流头。</summary>
    /// <param name="stdin">子进程的标准输入。</param>
    /// <returns>去掉 BOM 后的流；无 BOM 时返回带前缀的包装流。</returns>
    public static System.IO.Stream Strip(System.IO.Stream stdin)
    {
        System.ArgumentNullException.ThrowIfNull(stdin);
        var probe = new byte[3];
        var read = 0;
        while (read < 3)
        {
            var n = stdin.Read(probe, read, 3 - read);
            if (n <= 0)
            {
                break;
            }

            read += n;
        }

        if (read == 3 && probe[0] == 0xEF && probe[1] == 0xBB && probe[2] == 0xBF)
        {
            return stdin;
        }

        return new PrefixedStream(stdin, probe, read);
    }

    /// <summary>先把预先读出的字节还给调用方，再透传底层流。</summary>
    private sealed class PrefixedStream(System.IO.Stream inner, byte[] prefix, int count) : System.IO.Stream
    {
        private int _pos;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int size)
        {
            if (_pos < count)
            {
                var n = System.Math.Min(size, count - _pos);
                System.Array.Copy(prefix, _pos, buffer, offset, n);
                _pos += n;
                return n;
            }

            return inner.Read(buffer, offset, size);
        }

        public override async System.Threading.Tasks.ValueTask<int> ReadAsync(System.Memory<byte> buffer, System.Threading.CancellationToken cancellationToken = default)
        {
            if (_pos < count)
            {
                var n = System.Math.Min(buffer.Length, count - _pos);
                prefix.AsSpan(_pos, n).CopyTo(buffer.Span);
                _pos += n;
                return n;
            }

            return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override long Seek(long offset, System.IO.SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int size) => throw new NotSupportedException();
    }
}
