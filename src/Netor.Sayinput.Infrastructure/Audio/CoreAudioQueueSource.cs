using System.Runtime.InteropServices;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Audio;

/// <summary>macOS AudioQueue 输入。只产出 16 kHz 单声道 float。</summary>
public sealed partial class CoreAudioQueueSource : IAudioSource
{
    private const uint LinearPcm = 0x6C70636D;
    private const uint FloatPacked = 9;
    private readonly object _gate = new();
    private nint _queue;
    private GCHandle _sinkHandle;
    private bool _running;
    private string? _deviceId;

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
                return _deviceId;
            }
        }
    }

    public IReadOnlyList<AudioDevice> EnumerateDevices() =>
        [new AudioDevice("default", "default", true)];

    public Task StartAsync(string? deviceId, Func<AudioBlock, bool> onBlock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(onBlock);
        ct.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException("AudioQueue 只在 macOS 上可用。");
        }

        lock (_gate)
        {
            if (_running)
            {
                return Task.CompletedTask;
            }

            var format = new AudioStreamBasicDescription
            {
                SampleRate = 16000,
                FormatId = LinearPcm,
                FormatFlags = FloatPacked,
                BytesPerPacket = 4,
                FramesPerPacket = 1,
                BytesPerFrame = 4,
                ChannelsPerFrame = 1,
                BitsPerChannel = 32,
            };
            var sink = new Sink(onBlock);
            var handle = GCHandle.Alloc(sink);
            var status = AudioQueueNewInput(ref format, Marshal.GetFunctionPointerForDelegate(Callback), GCHandle.ToIntPtr(handle), 0, 0, 0, out var queue);
            if (status != 0 || queue == 0)
            {
                handle.Free();
                throw new InvalidOperationException("AudioQueue 无法打开输入。");
            }

            status = AudioQueueAllocateBuffer(queue, 320 * 4, out var buffer);
            if (status != 0)
            {
                AudioQueueDispose(queue, 1);
                handle.Free();
                throw new InvalidOperationException("AudioQueue 无法分配缓冲。");
            }

            _sinkHandle = handle;
            AudioQueueEnqueueBuffer(queue, buffer, 0, 0);
            status = AudioQueueStart(queue, 0);
            if (status != 0)
            {
                AudioQueueDispose(queue, 1);
                handle.Free();
                throw new InvalidOperationException("AudioQueue 无法开始采集。");
            }

            _queue = queue;
            _deviceId = string.IsNullOrWhiteSpace(deviceId) ? "default" : deviceId;
            _running = true;
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_queue != 0)
            {
                AudioQueueStop(_queue, 1);
                AudioQueueDispose(_queue, 1);
                _queue = 0;
            }

            if (_sinkHandle.IsAllocated)
            {
                _sinkHandle.Free();
            }

            _running = false;
        }

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        StopAsync(CancellationToken.None);
        return ValueTask.CompletedTask;
    }

    private static readonly QueueInputCallback Callback = InputCallback;

    private delegate void QueueInputCallback(nint userData, nint queue, nint buffer, nint startTime, uint packets, nint descriptions);

    private static void InputCallback(nint userData, nint queue, nint buffer, nint startTime, uint packets, nint descriptions)
    {
        _ = startTime;
        _ = packets;
        _ = descriptions;
        var handle = GCHandle.FromIntPtr(userData);
        if (handle.Target is Sink sink && buffer != 0)
        {
            var header = Marshal.PtrToStructure<AudioQueueBuffer>(buffer);
            if (header.Data != 0 && header.DataByteSize >= 4)
            {
                var count = (int)(header.DataByteSize / 4);
                var samples = new float[count];
                Marshal.Copy(header.Data, samples, 0, count);
                sink.OnBlock(new AudioBlock(samples, 16000, DateTimeOffset.UtcNow));
            }
        }

        if (queue != 0 && buffer != 0)
        {
            AudioQueueEnqueueBuffer(queue, buffer, 0, 0);
        }
    }

    private sealed class Sink(Func<AudioBlock, bool> onBlock)
    {
        public Func<AudioBlock, bool> OnBlock { get; } = onBlock;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioStreamBasicDescription
    {
        public double SampleRate;
        public uint FormatId;
        public uint FormatFlags;
        public uint BytesPerPacket;
        public uint FramesPerPacket;
        public uint BytesPerFrame;
        public uint ChannelsPerFrame;
        public uint BitsPerChannel;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioQueueBuffer
    {
        public uint Capacity;
        public nint Data;
        public uint DataByteSize;
        public nint UserData;
        public uint PacketDescriptionCapacity;
        public nint PacketDescriptions;
    }

    [LibraryImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
    private static partial int AudioQueueNewInput(
        ref AudioStreamBasicDescription format,
        nint callback,
        nint userData,
        nint runLoop,
        nint mode,
        uint flags,
        out nint queue);

    [LibraryImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
    private static partial int AudioQueueAllocateBuffer(nint queue, uint bytes, out nint buffer);

    [LibraryImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
    private static partial int AudioQueueEnqueueBuffer(nint queue, nint buffer, uint packets, nint descriptions);

    [LibraryImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
    private static partial int AudioQueueStart(nint queue, nint startTime);

    [LibraryImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
    private static partial int AudioQueueStop(nint queue, int immediate);

    [LibraryImport("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
    private static partial int AudioQueueDispose(nint queue, int immediate);
}
