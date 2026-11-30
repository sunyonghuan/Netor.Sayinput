using System.Runtime.InteropServices;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>Windows 共享模式 WASAPI 采集会话，通过手工 vtable 调用（<see cref="WasapiInterop"/>）。</summary>
internal sealed unsafe class WasapiCaptureSession : IDisposable
{
    private readonly nint _client;
    private readonly nint _capture;
    private readonly int _channels;
    private readonly int _bits;
    private readonly bool _floating;
    private readonly int _targetRate;
    private readonly int _sourceRate;
    private readonly List<float> _pending = [];

    public int SampleRate => _targetRate;

    private WasapiCaptureSession(nint client, nint capture, int channels, int bits, bool floating, int sourceRate)
    {
        _client = client;
        _capture = capture;
        _channels = Math.Max(1, channels);
        _bits = bits;
        _floating = floating;
        _targetRate = 16000;
        _sourceRate = sourceRate < 1 ? _targetRate : sourceRate;
        WasapiInterop.ThrowOnFailure(WasapiInterop.AudioClient.Start(_client));
    }

    private nint Client => _client;

    public static WasapiCaptureSession Open(string? deviceId)
    {
        var enumerator = WasapiInterop.CreateDeviceEnumerator();
        nint device = 0;
        nint client = 0;
        nint capture = 0;
        nint formatPtr = 0;
        try
        {
            WasapiInterop.ThrowOnFailure(string.IsNullOrWhiteSpace(deviceId)
                ? WasapiInterop.Enumerator.GetDefaultAudioEndpoint(enumerator, WasapiInterop.DataFlowCapture, WasapiInterop.RoleConsole, out device)
                : WasapiInterop.Enumerator.GetDevice(enumerator, deviceId, out device));

            WasapiInterop.ThrowOnFailure(WasapiInterop.Device.Activate(device, WasapiInterop.IidAudioClient, WasapiInterop.ClsCtxInProcServer, out client));
            WasapiInterop.ThrowOnFailure(WasapiInterop.AudioClient.GetMixFormat(client, out formatPtr));
            var format = *(WAVEFORMATEX*)formatPtr;
            WasapiInterop.ThrowOnFailure(WasapiInterop.AudioClient.Initialize(
                client,
                WasapiInterop.ShareModeShared,
                0,
                WasapiInterop.BufferDurationHns,
                 0,
                 formatPtr,
                 Guid.Empty));
             WasapiInterop.ThrowOnFailure(WasapiInterop.AudioClient.GetServiceForCapture(client, WasapiInterop.IidAudioCaptureClient, out capture));

            var floating = format.wFormatTag == 3 || IsFloatExtensible(formatPtr, format);
            var session = new WasapiCaptureSession(client, capture, format.nChannels, format.wBitsPerSample, floating, (int)format.nSamplesPerSec);
            client = 0;
            capture = 0;
            return session;
        }
        finally
        {
            WasapiInterop.Release(capture);
            WasapiInterop.Release(client);
            WasapiInterop.Release(device);
            WasapiInterop.Release(enumerator);
            if (formatPtr != 0)
            {
                Marshal.FreeCoTaskMem(formatPtr);
            }
        }
    }

    public static IReadOnlyList<AudioDevice> Enumerate()
    {
        var enumerator = WasapiInterop.CreateDeviceEnumerator();
        var list = new List<AudioDevice>();
        try
        {
            string? defaultId = null;
            if (WasapiInterop.Enumerator.GetDefaultAudioEndpoint(enumerator, WasapiInterop.DataFlowCapture, WasapiInterop.RoleConsole, out var defaultDevice) >= 0)
            {
                try
                {
                    defaultId = WasapiInterop.Device.GetId(defaultDevice);
                }
                finally
                {
                    WasapiInterop.Release(defaultDevice);
                }
            }

            if (WasapiInterop.Enumerator.EnumAudioEndpoints(enumerator, WasapiInterop.DataFlowCapture, WasapiInterop.DeviceStateActive, out var collection) < 0)
            {
                return list;
            }

            try
            {
                if (WasapiInterop.Collection.GetCount(collection, out var count) < 0)
                {
                    return list;
                }

                for (uint i = 0; i < count; i++)
                {
                    if (WasapiInterop.Collection.Item(collection, i, out var device) < 0)
                    {
                        continue;
                    }

                    try
                    {
                        var id = WasapiInterop.Device.GetId(device);
                        if (string.IsNullOrEmpty(id))
                        {
                            continue;
                        }

                        list.Add(new AudioDevice(
                            id,
                            WasapiDeviceName.Read(device),
                            string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase)));
                    }
                    finally
                    {
                        WasapiInterop.Release(device);
                    }
                }
            }
            finally
            {
                WasapiInterop.Release(collection);
            }
        }
        finally
        {
            WasapiInterop.Release(enumerator);
        }

        return list;
    }

    public int Read(float[] block, CancellationToken stop)
    {
        while (_pending.Count < block.Length && !stop.IsCancellationRequested)
        {
            WasapiInterop.ThrowOnFailure(WasapiInterop.CaptureClient.GetNextPacketSize(_capture, out var packet));
            if (packet == 0)
            {
                Thread.Sleep(5);
                continue;
            }

            WasapiInterop.ThrowOnFailure(WasapiInterop.CaptureClient.GetBuffer(_capture, out var data, out var frames, out var flags, out _, out _));
            try
            {
                if (frames > 0 && (flags & WasapiInterop.BufferFlagsSilent) == 0 && data != 0)
                {
                    Append(data, frames);
                }
                else if (frames > 0)
                {
                    for (var i = 0; i < frames; i++)
                    {
                        _pending.Add(0);
                    }
                }
            }
            finally
            {
                WasapiInterop.CaptureClient.ReleaseBuffer(_capture, frames);
            }
        }

        var count = Math.Min(block.Length, _pending.Count);
        if (count == 0)
        {
            return 0;
        }

        _pending.CopyTo(0, block, 0, count);
        _pending.RemoveRange(0, count);
        return count;
    }

    public void Dispose()
    {
        try
        {
            WasapiInterop.AudioClient.Stop(Client);
        }
        catch (COMException)
        {
        }
        finally
        {
            WasapiInterop.Release(_capture);
            WasapiInterop.Release(_client);
        }
    }

    private void Append(nint data, uint frames)
    {
        var mono = new float[frames];
        var bytesPerSample = Math.Max(1, _bits / 8);
        var frameBytes = bytesPerSample * _channels;
        for (var i = 0; i < frames; i++)
        {
            float sum = 0;
            for (var channel = 0; channel < _channels; channel++)
            {
                sum += ReadSample(data + (i * frameBytes) + (channel * bytesPerSample));
            }

            mono[i] = sum / _channels;
        }

        AudioResampler.AppendMono(_pending, mono, _sourceRate, _targetRate);
    }

    private float ReadSample(nint address)
    {
        if (_floating && _bits == 32)
        {
            return Math.Clamp(*(float*)address, -1f, 1f);
        }

        if (_bits == 16)
        {
            return *(short*)address / 32768f;
        }

        if (_bits == 32)
        {
            return *(int*)address / 2147483648f;
        }

        return 0;
    }

    private static bool IsFloatExtensible(nint formatPtr, WAVEFORMATEX format)
    {
        if (format.wFormatTag != 0xFFFE || format.cbSize < 22)
        {
            return false;
        }

        var sub = *(Guid*)(formatPtr + 24);
        return sub == new Guid("00000003-0000-0010-8000-00aa00389b71");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }
}
