using System.Buffers;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;

namespace Netor.Sayinput.Infrastructure.Speech;

/// <summary>通过 Windows Media Foundation 将内存中的 MP3 解码为16 kHz 单声道 PCM16 WAV。</summary>
[SupportedOSPlatform("windows")]
internal sealed partial class MediaFoundationMp3Transcoder(ILogger? logger = null)
{
    private const uint FirstAudioStream = 0xFFFF_FFFD;
    private const uint ReaderError = 0x1, EndOfStream = 0x2, CurrentTypeChanged = 0x20;
    private static readonly Guid MajorType = new("48EBA18E-F8C9-4687-BF11-0A74C9F96A8F");
    private static readonly Guid Subtype = new("F7E34C9A-42E8-4714-B74B-CB29D72C35E5");
    private static readonly Guid Audio = new("73647561-0000-0010-8000-00AA00389B71");
    private static readonly Guid Pcm = new("00000001-0000-0010-8000-00AA00389B71");
    private static readonly Guid Channels = new("37E48BF5-645E-4C5B-89DE-ADA9E29B696A");
    private static readonly Guid SampleRate = new("5FAEEAE7-0290-4C31-9E8A-C534F68D9DBA");
    private static readonly Guid BitsPerSample = new("F2DEB57F-40FA-4764-AA33-ED4F2D1FF669");

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint flags);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    public byte[]? Transcode(ReadOnlyMemory<byte> mp3)
    {
        if (mp3.IsEmpty)
            return null;

        bool initializedCom = false, startedMf = false;
        nint stream = 0, reader = 0, requestedType = 0;
        try
        {
            var hr = CoInitializeEx(0, 0); // COINIT_MULTITHREADED
            initializedCom = hr >= 0;
            if (hr != unchecked((int)0x80010106)) // RPC_E_CHANGED_MODE: use existing apartment.
                Marshal.ThrowExceptionForHR(hr);
            Marshal.ThrowExceptionForHR(MFStartup(0x0002_0070, 0));
            startedMf = true;
            stream = CreateByteStream(mp3.Span);
            Marshal.ThrowExceptionForHR(MFCreateSourceReaderFromByteStream(stream, 0, out reader));
            Marshal.ThrowExceptionForHR(MFCreateMediaType(out requestedType));
            Marshal.ThrowExceptionForHR(SetGuid(requestedType, MajorType, Audio));
            Marshal.ThrowExceptionForHR(SetGuid(requestedType, Subtype, Pcm));
            Marshal.ThrowExceptionForHR(SetUInt32(requestedType, BitsPerSample, 16));
            Marshal.ThrowExceptionForHR(SetUInt32(requestedType, SampleRate, 16_000));
            Marshal.ThrowExceptionForHR(SetUInt32(requestedType, Channels, 1));
            Marshal.ThrowExceptionForHR(SetUInt32(requestedType, new Guid("322DE230-9EEB-43BD-AB7A-FF412251541D"), 2));
            Marshal.ThrowExceptionForHR(SetUInt32(requestedType, new Guid("1AAB75C8-CFEF-451C-AB95-AC034B8E1731"), 32_000));
            Marshal.ThrowExceptionForHR(SetCurrentMediaType(reader, FirstAudioStream, requestedType));
            var wav = DecodeAll(reader);
            logger?.LogInformation("[TTS] MP3 转码完成: {In} 字节 → WAV {Out} 字节", mp3.Length, wav.Length);
            return wav;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "[TTS] MP3 转码失败。");
            return null;
        }
        finally
        {
            Release(requestedType);
            Release(reader);
            Release(stream);
            if (startedMf)
                MFShutdown();
            if (initializedCom)
                CoUninitialize();
        }
    }

    private static (int Rate, short Channels) ReadFormat(nint reader)
    {
        Marshal.ThrowExceptionForHR(GetCurrentMediaType(reader, FirstAudioStream, out var type));
        try
        {
            Marshal.ThrowExceptionForHR(GetGuid(type, Subtype, out var subtype));
            Marshal.ThrowExceptionForHR(GetUInt32(type, Channels, out var channels));
            Marshal.ThrowExceptionForHR(GetUInt32(type, SampleRate, out var rate));
            Marshal.ThrowExceptionForHR(GetUInt32(type, BitsPerSample, out var bits));
            if (subtype != Pcm || bits != 16 || channels != 1 || rate != 16_000)
                throw new InvalidDataException("解码器未提供可播放的 PCM16 音频格式。");
            return ((int)rate, (short)channels);
        }
        finally
        {
            Release(type);
        }
    }

    private static byte[] DecodeAll(nint reader)
    {
        var format = ReadFormat(reader);
        var pcm = new ArrayBufferWriter<byte>();
        while (true)
        {
            var hr = ReadSample(reader, FirstAudioStream, out var flags, out var sample);
            try
            {
                Marshal.ThrowExceptionForHR(hr);
                if ((flags & ReaderError) != 0)
                    throw new InvalidDataException("Media Foundation 报告解码错误。");
                if ((flags & CurrentTypeChanged) != 0)
                {
                    var next = ReadFormat(reader);
                    if (pcm.WrittenCount > 0 && next != format)
                        throw new InvalidDataException("解码过程中 PCM 格式发生变化。");
                    format = next;
                }
                if (sample != 0)
                    AppendSample(sample, format.Channels * sizeof(short), pcm);
            }
            finally
            {
                Release(sample);
            }
            if ((flags & EndOfStream) != 0)
                break;
        }
        if (pcm.WrittenCount == 0)
            throw new InvalidDataException("MP3 解码结果为空。");
        return WavPcm.CreatePcm16(format.Rate, format.Channels, MemoryMarshal.Cast<byte, short>(pcm.WrittenSpan));
    }

    private static unsafe void AppendSample(nint sample, int frameBytes, ArrayBufferWriter<byte> pcm)
    {
        Marshal.ThrowExceptionForHR(ConvertToContiguousBuffer(sample, out var buffer));
        try
        {
            Marshal.ThrowExceptionForHR(Lock(buffer, out var data, out var capacity, out var length));
            try
            {
                if (length > capacity || (data == 0 && length != 0) || length % frameBytes != 0)
                    throw new InvalidDataException("解码器返回无效的 PCM 缓冲区。");
                if (length > WavPcm.MaxBytes - 44 - pcm.WrittenCount)
                    throw new InvalidDataException("解码结果超过 WAV 播放大小限制。");
                pcm.Write(new ReadOnlySpan<byte>((void*)data, (int)length));
            }
            finally
            {
                Marshal.ThrowExceptionForHR(Unlock(buffer));
            }
        }
        finally
        {
            Release(buffer);
        }
    }
}
