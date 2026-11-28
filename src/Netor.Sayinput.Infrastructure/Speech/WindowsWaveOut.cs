using System.Runtime.InteropServices;

namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>用 winmm 播放一段 16 位 PCM。取消时立即复位设备。</summary>
internal static partial class WindowsWaveOut
{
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
                    await Task.Delay(20, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                session.Reset();
                throw;
            }
        }
    }

    private sealed class WaveSession : IDisposable
    {
        private readonly GCHandle _buffer;
        private readonly GCHandle _header;
        private readonly nint _wave;
        private readonly bool _prepared;
        private bool _closed;

        private WaveSession(GCHandle buffer, GCHandle header, nint wave, bool prepared)
        {
            _buffer = buffer;
            _header = header;
            _wave = wave;
            _prepared = prepared;
        }

        public bool IsDone
        {
            get
            {
                var header = (WaveHeader)_header.Target!;
                return (header.Flags & 0x1) != 0;
            }
        }

        public static WaveSession? TryStart(ReadOnlySpan<byte> wav, ParsedWav parsed)
        {
            var pcm = wav.Slice(parsed.DataOffset, parsed.DataLength).ToArray();
            var buffer = GCHandle.Alloc(pcm, GCHandleType.Pinned);
            var header = GCHandle.Alloc(new WaveHeader
            {
                Data = buffer.AddrOfPinnedObject(),
                BufferLength = (uint)pcm.Length,
            }, GCHandleType.Pinned);
            var format = GCHandle.Alloc(new WaveFormat
            {
                FormatTag = 1,
                Channels = (ushort)parsed.Channels,
                SamplesPerSec = (uint)parsed.SampleRate,
                AvgBytesPerSec = (uint)(parsed.SampleRate * parsed.Channels * 2),
                BlockAlign = (ushort)(parsed.Channels * 2),
                BitsPerSample = 16,
            }, GCHandleType.Pinned);

            nint wave = 0;
            var prepared = false;
            var started = false;
            try
            {
                if (waveOutOpen(out wave, unchecked((uint)-1), format.AddrOfPinnedObject(), 0, 0, 0) != 0)
                    return null;
                var headerSize = (uint)Marshal.SizeOf<WaveHeader>();
                if (waveOutPrepareHeader(wave, header.AddrOfPinnedObject(), headerSize) != 0)
                    return null;
                prepared = true;
                if (waveOutWrite(wave, header.AddrOfPinnedObject(), headerSize) != 0)
                    return null;
                started = true;
                return new WaveSession(buffer, header, wave, prepared);
            }
            finally
            {
                format.Free();
                if (!started)
                    Release(wave, prepared, header, buffer);
            }
        }

        private static void Release(nint wave, bool prepared, GCHandle header, GCHandle buffer)
        {
            if (wave != 0)
            {
                waveOutReset(wave);
                if (prepared)
                    waveOutUnprepareHeader(wave, header.AddrOfPinnedObject(), (uint)Marshal.SizeOf<WaveHeader>());
                waveOutClose(wave);
            }

            if (header.IsAllocated)
                header.Free();
            if (buffer.IsAllocated)
                buffer.Free();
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
            if (_wave != 0)
            {
                waveOutReset(_wave);
                if (_prepared)
                    waveOutUnprepareHeader(_wave, _header.AddrOfPinnedObject(), (uint)Marshal.SizeOf<WaveHeader>());
                waveOutClose(_wave);
            }

            if (_header.IsAllocated)
                _header.Free();
            if (_buffer.IsAllocated)
                _buffer.Free();
        }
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
