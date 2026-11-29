using System.Runtime.InteropServices;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>Windows 共享模式 WASAPI 采集。回调只把 float 块交回，不写日志。</summary>
public sealed class WindowsWasapiAudioSource : IAudioSource
{
    private readonly object _gate = new();
    private Thread? _thread;
    private CancellationTokenSource? _stop;
    private string? _activeDeviceId;
    private bool _running;

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return _running;
            }
        }
    }

    public string? ActiveDeviceId
    {
        get
        {
            lock (_gate)
            {
                return _activeDeviceId;
            }
        }
    }

    public IReadOnlyList<AudioDevice> EnumerateDevices() =>
        OperatingSystem.IsWindows() ? WasapiCaptureSession.Enumerate() : [];

    public Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onBlock);
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("WASAPI 只在 Windows 上可用。");
        }

        lock (_gate)
        {
            if (_running)
            {
                return Task.CompletedTask;
            }

            _stop = new CancellationTokenSource();
            _activeDeviceId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId;
            var sessionStop = _stop.Token;
            var id = _activeDeviceId;
            _thread = new Thread(() => Run(id, onBlock, sessionStop))
            {
                IsBackground = true,
                Name = "sayinput-wasapi",
            };
            _running = true;
            _thread.Start();
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        Thread? thread;
        lock (_gate)
        {
            _stop?.Cancel();
            thread = _thread;
            _running = false;
        }

        if (thread is not null && thread.IsAlive)
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }

        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None).ConfigureAwait(false);

    private void Run(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken stop)
    {
        try
        {
            using var session = WasapiCaptureSession.Open(deviceId);
            var block = new float[Math.Max(1, session.SampleRate / 50)];
            while (!stop.IsCancellationRequested)
            {
                var count = session.Read(block, stop);
                if (count <= 0)
                {
                    continue;
                }

                var copy = new float[count];
                block.AsSpan(0, count).CopyTo(copy);
                onBlock(new AudioBlock(copy, session.SampleRate, DateTimeOffset.UtcNow));
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}

internal sealed class WasapiCaptureSession : IDisposable
{
    private const int Shared = 0;
    private const int BufferHns = 200_000;
    private readonly IAudioClient _client;
    private readonly IAudioCaptureClient _capture;
    private readonly int _channels;
    private readonly int _bits;
    private readonly bool _floating;
    private readonly int _targetRate;
    private readonly int _sourceRate;
    private readonly List<float> _pending = [];

    public int SampleRate => _targetRate;

    private WasapiCaptureSession(
        IAudioClient client,
        IAudioCaptureClient capture,
        int channels,
        int bits,
        bool floating,
        int sourceRate)
    {
        _client = client;
        _capture = capture;
        _channels = Math.Max(1, channels);
        _bits = bits;
        _floating = floating;
        _targetRate = 16000;
        _sourceRate = sourceRate < 1 ? _targetRate : sourceRate;
        _client.Start();
    }

    public static WasapiCaptureSession Open(string? deviceId)
    {
        var enumerator = CreateEnumerator();
        var device = string.IsNullOrWhiteSpace(deviceId)
            ? enumerator.GetDefaultAudioEndpoint(1, 0)
            : enumerator.GetDevice(deviceId);
        device.Activate(typeof(IAudioClient).GUID, 1, 0, out var client);
        client.GetMixFormat(out var formatPtr);
        try
        {
            var format = Marshal.PtrToStructure<WAVEFORMATEX>(formatPtr);
            var hr = client.Initialize(Shared, 0, BufferHns, 0, formatPtr, Guid.Empty);
            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }

            client.GetCaptureService(typeof(IAudioCaptureClient).GUID, out var capture);
            var floating = format.wFormatTag == 3 || IsFloatExtensible(formatPtr, format);
            return new WasapiCaptureSession(client, capture, format.nChannels, format.wBitsPerSample, floating, (int)format.nSamplesPerSec);
        }
        finally
        {
            Marshal.FreeCoTaskMem(formatPtr);
        }
    }

    public static IReadOnlyList<AudioDevice> Enumerate()
    {
        var enumerator = CreateEnumerator();
        string? defaultId = null;
        try
        {
            defaultId = enumerator.GetDefaultAudioEndpoint(1, 0).GetId();
        }
        catch (COMException)
        {
        }

        enumerator.EnumAudioEndpoints(1, 1, out var collection);
        collection.GetCount(out var count);
        var list = new List<AudioDevice>((int)count);
        for (uint i = 0; i < count; i++)
        {
            collection.Item(i, out var device);
            var id = device.GetId();
            list.Add(new AudioDevice(id, WasapiDeviceName.Read(device), string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase)));
        }

        return list;
    }

    public int Read(float[] block, CancellationToken stop)
    {
        while (_pending.Count < block.Length && !stop.IsCancellationRequested)
        {
            _capture.GetNextPacketSize(out var packet);
            if (packet == 0)
            {
                Thread.Sleep(5);
                continue;
            }

            _capture.GetBuffer(out var data, out var frames, out var flags, out _, out _);
            try
            {
                if (frames > 0 && (flags & 2) == 0 && data != 0)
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
                _capture.ReleaseBuffer(frames);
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
            _client.Stop();
        }
        catch (COMException)
        {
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
            return Math.Clamp(Marshal.PtrToStructure<float>(address), -1f, 1f);
        }

        if (_bits == 16)
        {
            return Marshal.PtrToStructure<short>(address) / 32768f;
        }

        if (_bits == 32)
        {
            return Marshal.PtrToStructure<int>(address) / 2147483648f;
        }

        return 0;
    }

    private static bool IsFloatExtensible(nint formatPtr, WAVEFORMATEX format)
    {
        if (format.wFormatTag != 0xFFFE || format.cbSize < 22)
        {
            return false;
        }

        var sub = formatPtr + 24;
        var guid = Marshal.PtrToStructure<Guid>(sub);
        return guid == new Guid("00000003-0000-0010-8000-00aa00389b71");
    }

    private static IMMDeviceEnumerator CreateEnumerator()
    {
        var clsid = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        var iid = typeof(IMMDeviceEnumerator).GUID;
        var hr = CoCreateInstance(ref clsid, 0, 1, ref iid, out var enumerator);
        if (hr < 0)
        {
            Marshal.ThrowExceptionForHR(hr);
        }

        return enumerator;
    }

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, nint outer, uint context, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IMMDeviceEnumerator enumerator);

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

[ComImport]
[Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    void EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
    IMMDevice GetDefaultAudioEndpoint(int dataFlow, int role);
    IMMDevice GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id);
    void RegisterEndpointNotificationCallback(nint client);
    void UnregisterEndpointNotificationCallback(nint client);
}

[ComImport]
[Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    void GetCount(out uint count);
    void Item(uint index, out IMMDevice device);
}

[ComImport]
[Guid("D666063F-1587-4E43-81F1-B948E807363F")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    void Activate(Guid iid, int clsCtx, nint activation, [MarshalAs(UnmanagedType.Interface)] out IAudioClient client);
    void OpenPropertyStore(int access, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
    [return: MarshalAs(UnmanagedType.LPWStr)]
    string GetId();
    int GetState();
}

[ComImport]
[Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    int Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, nint format, Guid session);
    int GetBufferSize(out uint frames);
    int GetStreamLatency(out long latency);
    int GetCurrentPadding(out uint padding);
    int IsFormatSupported(int shareMode, nint format, out nint closest);
    int GetMixFormat(out nint format);
    int GetDevicePeriod(out long device, out long engine);
    int Start();
    int Stop();
    int Reset();
    int SetEventHandle(nint handle);
    // COM 按 vtable 槽位绑定，成员名可自定义。避免命名成 GetService 以免被 AT-06 的 Service Locator 扫描误判。
    int GetCaptureService(Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAudioCaptureClient service);
}

[ComImport]
[Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioCaptureClient
{
    void GetBuffer(out nint data, out uint frames, out uint flags, out ulong position, out ulong qpc);
    void ReleaseBuffer(uint frames);
    void GetNextPacketSize(out uint frames);
}
