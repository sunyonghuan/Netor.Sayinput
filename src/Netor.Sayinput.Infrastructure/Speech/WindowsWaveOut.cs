using System.Runtime.InteropServices;

namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>
/// 用 winmm 播放一段 16 位 PCM。整段数据按固定大小分块、两个缓冲槽轮转投递，
/// 避免单块过大时驱动拆批投递造成断续；取消时立即复位设备。
/// </summary>
internal static partial class WindowsWaveOut
{
    /// <summary>单块目标时长：200ms。</summary>
    private const int ChunkMilliseconds = 200;

    /// <summary>块大小下限：低于 4KB 时投递过于频繁。</summary>
    private const int MinChunkBytes = 4 * 1024;

    /// <summary>块大小上限：超过 64KB 时部分驱动会拆批，反而造成可听断续。</summary>
    private const int MaxChunkBytes = 64 * 1024;

    /// <summary>缓冲槽位数（双缓冲轮转）。</summary>
    private const int SlotCount = 2;

    /// <summary>完成状态轮询间隔。</summary>
    private const int PollMilliseconds = 10;

    /// <summary>WAVEHDR.Flags 的 WHDR_DONE 位。</summary>
    private const uint WhdrDone = 0x1;

    public static async Task PlayAsync(ReadOnlyMemory<byte> wav, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows() || !WavPcm.TryParse(wav.Span, out var parsed))
            return;

        var session = WaveSession.TryStart(wav.Span, parsed);
        if (session is null)
            return;

        using (session)
        {
            try
            {
                while (!session.IsDone)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await Task.Delay(PollMilliseconds, cancellationToken).ConfigureAwait(false);
                    session.Pump();
                }
            }
            catch (OperationCanceledException)
            {
                session.Reset();
                throw;
            }
        }
    }

    /// <summary>
    /// 块大小 = 200ms 对应字节数，先向下对齐到 BlockAlign 的整数倍，
    /// 再夹到 [4KB, 64KB]，最后再对齐一次，保证每次 waveOutWrite 都是整帧。
    /// </summary>
    internal static int ComputeChunkBytes(int bytesPerSecond, int blockAlign)
    {
        if (blockAlign <= 0)
            blockAlign = 1;

        var chunk = (int)Math.Min((long)bytesPerSecond * ChunkMilliseconds / 1000, MaxChunkBytes);
        chunk -= chunk % blockAlign;
        chunk = Math.Clamp(chunk, MinChunkBytes, MaxChunkBytes);
        return chunk - chunk % blockAlign;
    }

    private sealed class WaveSession : IDisposable
    {
        private readonly GCHandle _pcm;
        private readonly GCHandle _headers;
        private readonly WaveHeader[] _headerData;
        private readonly nint _pcmBase;
        private readonly nint _headersBase;
        private readonly nint _wave;
        private readonly uint _headerSize;
        private readonly int _chunkBytes;
        private readonly int _totalBytes;
        private readonly bool[] _queued = new bool[SlotCount];
        private int _prepared;
        private int _nextOffset;
        private int _lastHeader = -1;
        private bool _allQueued;
        private bool _closed;

        private WaveSession(
            GCHandle pcm,
            GCHandle headers,
            WaveHeader[] headerData,
            nint wave,
            int prepared,
            int chunkBytes,
            int totalBytes)
        {
            _pcm = pcm;
            _headers = headers;
            _headerData = headerData;
            _wave = wave;
            _prepared = prepared;
            _chunkBytes = chunkBytes;
            _totalBytes = totalBytes;
            _pcmBase = pcm.AddrOfPinnedObject();
            _headersBase = headers.AddrOfPinnedObject();
            _headerSize = (uint)Marshal.SizeOf<WaveHeader>();
        }

        /// <summary>所有块都已投递，且最后一块的 WHDR_DONE 已置位，才算播放完成。</summary>
        public bool IsDone
        {
            get
            {
                if (!_allQueued)
                    return false;

                // 没有任何块成功投递时不能空等，直接视为结束。
                if (_lastHeader < 0)
                    return true;

                return (_headerData[_lastHeader].Flags & WhdrDone) != 0;
            }
        }

        public static WaveSession? TryStart(ReadOnlySpan<byte> wav, ParsedWav parsed)
        {
            var pcm = wav.Slice(parsed.DataOffset, parsed.DataLength).ToArray();
            var blockAlign = parsed.Channels * 2;
            var chunkBytes = ComputeChunkBytes(parsed.SampleRate * blockAlign, blockAlign);
            var headerSize = (uint)Marshal.SizeOf<WaveHeader>();

            var buffer = GCHandle.Alloc(pcm, GCHandleType.Pinned);
            var headerData = new WaveHeader[SlotCount];
            var headers = GCHandle.Alloc(headerData, GCHandleType.Pinned);
            var format = GCHandle.Alloc(new WaveFormat
            {
                FormatTag = 1,
                Channels = (ushort)parsed.Channels,
                SamplesPerSec = (uint)parsed.SampleRate,
                AvgBytesPerSec = (uint)(parsed.SampleRate * parsed.Channels * 2),
                BlockAlign = (ushort)blockAlign,
                BitsPerSample = 16,
            }, GCHandleType.Pinned);

            nint wave = 0;
            var prepared = 0;
            var started = false;
            try
            {
                if (waveOutOpen(out wave, unchecked((uint)-1), format.AddrOfPinnedObject(), 0, 0, 0) != 0)
                    return null;

                // 两个缓冲槽各准备一个 header，之后反复复用，句柄数量与音频长度无关。
                for (var slot = 0; slot < SlotCount; slot++)
                {
                    if (waveOutPrepareHeader(wave, HeaderPointer(headers, slot, headerSize), headerSize) != 0)
                        return null;
                    prepared++;
                }

                var session = new WaveSession(buffer, headers, headerData, wave, prepared, chunkBytes, pcm.Length);
                session.QueueInitial();
                started = true;
                return session;
            }
            finally
            {
                format.Free();
                if (!started)
                    Release(wave, buffer, headers, prepared, headerSize);
            }
        }

        /// <summary>开场先填满两个缓冲槽，后续补块由 <see cref="Pump"/> 完成。</summary>
        private void QueueInitial()
        {
            for (var slot = 0; slot < SlotCount; slot++)
            {
                if (!TryQueue(slot))
                    break;
            }
        }

        /// <summary>轮转双缓冲：把已播完的槽位填上新数据重新投递。</summary>
        public void Pump()
        {
            for (var slot = 0; slot < SlotCount; slot++)
            {
                if (!_queued[slot] || (_headerData[slot].Flags & WhdrDone) == 0)
                    continue;

                _queued[slot] = false;
                TryQueue(slot);
            }
        }

        /// <summary>把下一块填入指定槽位并投递；数据耗尽或投递失败时标记全部投递完毕。</summary>
        private bool TryQueue(int slot)
        {
            if (_allQueued || _nextOffset >= _totalBytes)
            {
                _allQueued = true;
                return false;
            }

            var length = Math.Min(_chunkBytes, _totalBytes - _nextOffset);
            ref var header = ref _headerData[slot];
            header.Data = _pcmBase + _nextOffset;
            header.BufferLength = (uint)length;
            header.Flags &= ~WhdrDone;
            if (waveOutWrite(_wave, _headersBase + slot * (int)_headerSize, _headerSize) != 0)
            {
                // 投递失败：不再继续排队，等已投递部分播完即结束。
                _allQueued = true;
                return false;
            }

            _queued[slot] = true;
            _nextOffset += length;
            _lastHeader = slot;
            return true;
        }

        public void Reset()
        {
            if (_wave != 0)
                waveOutReset(_wave);
        }

        public void Dispose()
        {
            if (_closed)
                return;
            _closed = true;
            Release(_wave, _pcm, _headers, _prepared, _headerSize);
        }

        /// <summary>收尾顺序：waveOutReset → 解除全部 header 准备 → waveOutClose → 释放 GCHandle。</summary>
        private static void Release(nint wave, GCHandle pcm, GCHandle headers, int prepared, uint headerSize)
        {
            if (wave != 0)
            {
                waveOutReset(wave);
                for (var slot = 0; slot < prepared; slot++)
                    waveOutUnprepareHeader(wave, HeaderPointer(headers, slot, headerSize), headerSize);
                waveOutClose(wave);
            }

            if (headers.IsAllocated)
                headers.Free();
            if (pcm.IsAllocated)
                pcm.Free();
        }

        private static nint HeaderPointer(GCHandle headers, int slot, uint headerSize) =>
            headers.AddrOfPinnedObject() + slot * (int)headerSize;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public nint Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public nint User;
        public uint Flags;
        public uint Loops;
        public nint Next;
        public nint Reserved;
    }

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutOpen(out nint wave, uint deviceId, nint format, nint callback, nint instance, uint flags);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutPrepareHeader(nint wave, nint header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutUnprepareHeader(nint wave, nint header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutWrite(nint wave, nint header, uint size);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutReset(nint wave);

    [LibraryImport("winmm.dll")]
    private static partial uint waveOutClose(nint wave);
}
