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
    /// <summary>仅包装，不读取 stdin。首次非空读取时才探测 BOM；原流仍由调用方释放。</summary>
    public static Stream Strip(Stream stdin)
    {
        ArgumentNullException.ThrowIfNull(stdin);
        return new BomStream(stdin);
    }

    // 单读者。探测进度跨读取保留，取消后重试也不会丢失已消费的前缀。
    private sealed class BomStream(Stream inner) : Stream
    {
        private readonly byte[] _prefix = new byte[3];
        private int _count;
        private int _pos;
        private bool _probing = true;
        private bool _eof;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            if (count == 0)
            {
                return 0;
            }

            while (_probing)
            {
                Advance(inner.Read(_prefix, _count, 1));
            }

            return _pos < _count || _eof
                ? Replay(buffer.AsSpan(offset, count))
                : inner.Read(buffer, offset, count);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ValidateBufferArguments(buffer, offset, count);
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.IsEmpty)
            {
                return 0;
            }

            while (_probing)
            {
                Advance(await inner.ReadAsync(_prefix.AsMemory(_count, 1), cancellationToken).ConfigureAwait(false));
            }

            return _pos < _count || _eof
                ? Replay(buffer.Span)
                : await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        private void Advance(int read)
        {
            if (read == 0)
            {
                _eof = true;
                _probing = false;
                return;
            }

            int index = _count++;
            if (_prefix[index] != System.Text.Encoding.UTF8.Preamble[index])
            {
                _probing = false;
            }
            else if (_count == _prefix.Length)
            {
                _probing = false;
                _count = 0; // 只有完整匹配才丢弃。
            }
        }

        private int Replay(Span<byte> buffer)
        {
            int n = Math.Min(buffer.Length, _count - _pos);
            _prefix.AsSpan(_pos, n).CopyTo(buffer);
            _pos += n;
            return n;
        }

        public override long Seek(long offset, System.IO.SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int size) => throw new NotSupportedException();
    }
}
