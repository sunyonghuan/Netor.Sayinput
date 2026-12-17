using System.IO.Pipes;
using Netor.Sayinput.Infrastructure.Realtime;
using System.Text.Json;

namespace Netor.Sayinput.Providers.MossLiveRealtime.Tests;

public sealed partial class RealtimeSessionFrameTests
{
    [TestMethod]
    [DataRow("", 1)]
    [DataRow("1800000000", 5)]
    [DataRow("EFBBBF1800000000", 8)]
    [DataRow("EFBBBF1800000000", 1)]
    [DataRow("EFBBBF", 1)]
    public async Task Stdin_IdleStartupThenFirstFrameAndEof(string hex, int chunkSize)
    {
        using var probe = new ServeProbe();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct = timeout.Token;
        // 保持写端打开且不写入；即使平台不支持取消管道读取，也要能超时清理进程。
        foreach (var state in new[] { "warming", "ready" })
        {
            var frame = await probe.ReadFrameAsync(ct).WaitAsync(ct);
            Assert.AreEqual(FrameProcessState, frame.Type);
            using var json = JsonDocument.Parse(frame.Payload);
            Assert.AreEqual(state, json.RootElement.GetProperty("state").GetString());
        }

        var input = Convert.FromHexString(hex);
        for (int i = 0; i < input.Length; i += chunkSize)
        {
            await probe.WriteRawAsync(input.AsMemory(i, Math.Min(chunkSize, input.Length - i)), ct);
        }

        if (input.Length >= HeaderLength)
        {
            var pong = await probe.ReadFrameAsync(ct).WaitAsync(ct);
            Assert.AreEqual(FramePong, pong.Type);
            Assert.IsEmpty(pong.Payload);
        }

        Assert.AreEqual(0, await probe.FinishAsync(ct));
    }

    [TestMethod]
    [DataRow("18", "18")]
    [DataRow("EF00", "EF00")]
    [DataRow("EFBB00", "EFBB00")]
    [DataRow("1800000000", "1800000000")]
    [DataRow("EFBBBF1800000000", "1800000000")]
    public async Task Stdin_ReplaysBytesBeforeWriterCloses(string hex, string expected)
    {
        using var writer = new AnonymousPipeServerStream(PipeDirection.Out);
        using var reader = new AnonymousPipeClientStream(PipeDirection.In, writer.ClientSafePipeHandle);
        using var stream = StdinBomStripper.Strip(reader);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct = timeout.Token;
        var bytes = new byte[expected.Length / 2];
        var pending = stream.ReadExactlyAsync(bytes, ct).AsTask();
        foreach (byte value in Convert.FromHexString(hex))
        {
            await writer.WriteAsync(new byte[] { value }, ct);
        }

        await pending.WaitAsync(ct);
        Assert.AreEqual(expected, Convert.ToHexString(bytes));
    }

    [TestMethod]
    [DataRow("EF")]
    [DataRow("EFBB")]
    public async Task Stdin_TruncatedBomReplaysBeforeEof(string hex)
    {
        using var writer = new AnonymousPipeServerStream(PipeDirection.Out);
        using var reader = new AnonymousPipeClientStream(PipeDirection.In, writer.ClientSafePipeHandle);
        using var stream = StdinBomStripper.Strip(reader);
        await writer.WriteAsync(Convert.FromHexString(hex));
        writer.Close();
        var bytes = new byte[hex.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            Assert.AreEqual(1, await stream.ReadAsync(bytes.AsMemory(i, 1)));
        }

        Assert.AreEqual(hex, Convert.ToHexString(bytes));
        Assert.AreEqual(0, await stream.ReadAsync(bytes));
    }

    [TestMethod]
    public async Task Stdin_PreCancelledReadDoesNotTouchInput()
    {
        using var input = new ControlledInput("EFBBBF1800000000");
        using var stream = StdinBomStripper.Strip(input);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var buffer = new byte[1];

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            stream.ReadAsync(buffer, 0, 1, cancellation.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            stream.ReadAsync(buffer.AsMemory(), cancellation.Token).AsTask());
        Assert.AreEqual(0, input.ReadCalls);
    }

    [TestMethod]
    public async Task Stdin_CancelAfterEfResumesBomAndReturnsOnlyPing()
    {
        using var cancellation = new CancellationTokenSource();
        using var input = new ControlledInput("EFBBBF1800000000", cancellation);
        using var stream = StdinBomStripper.Strip(input);
        var ping = new byte[HeaderLength];

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            stream.ReadAsync(ping.AsMemory(), cancellation.Token).AsTask());
        Assert.AreEqual(1, input.BytesRead);

        await stream.ReadExactlyAsync(ping);
        Assert.AreEqual("1800000000", Convert.ToHexString(ping));
        Assert.AreEqual(0, await stream.ReadAsync(ping.AsMemory()));
    }

    [TestMethod]
    public async Task Stdin_EmptyReadsDoNotProbe()
    {
        using var input = new ControlledInput("EFBBBF1800000000");
        using var stream = StdinBomStripper.Strip(input);
        var buffer = new byte[1];

        Assert.AreEqual(0, stream.Read(buffer, 0, 0));
        Assert.AreEqual(0, await stream.ReadAsync(buffer, 0, 0, CancellationToken.None));
        Assert.AreEqual(0, await stream.ReadAsync(Memory<byte>.Empty));
        Assert.AreEqual(0, input.ReadCalls);
        Assert.AreEqual(1, stream.Read(buffer, 0, 1));
        Assert.AreEqual((byte)0x18, buffer[0]);
    }

    [TestMethod]
    [DataRow("EFBB00123456", "EFBB00123456")]
    [DataRow("EFBBBF1800000000", "1800000000")]
    public async Task Stdin_AlternatingArrayAndMemoryReadsPreserveBytes(string hex, string expected)
    {
        using var input = new ControlledInput(hex);
        using var stream = StdinBomStripper.Strip(input);
        var bytes = new byte[expected.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
        {
            int read = i % 2 == 0
                ? await stream.ReadAsync(bytes, i, 1, CancellationToken.None)
                : await stream.ReadAsync(bytes.AsMemory(i, 1));
            Assert.AreEqual(1, read);
        }

        Assert.AreEqual(expected, Convert.ToHexString(bytes));
        Assert.AreEqual(0, await stream.ReadAsync(bytes, 0, 1, CancellationToken.None));
        Assert.AreEqual(0, await stream.ReadAsync(bytes.AsMemory()));
    }

    private sealed class ControlledInput(string hex, CancellationTokenSource? cancelAfterFirst = null) : Stream
    {
        private readonly byte[] _bytes = Convert.FromHexString(hex);
        public int ReadCalls { get; private set; }
        public int BytesRead { get; private set; }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadNext(buffer.AsSpan(offset, count), CancellationToken.None);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(ReadNext(buffer.Span, cancellationToken));

        private int ReadNext(Span<byte> buffer, CancellationToken cancellationToken)
        {
            ReadCalls++;
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.IsEmpty || BytesRead == _bytes.Length)
            {
                return 0;
            }

            buffer[0] = _bytes[BytesRead++];
            // 首字节已交付，下一次读取才能观察到取消。
            if (BytesRead == 1)
            {
                cancelAfterFirst?.Cancel();
            }

            return 1;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
