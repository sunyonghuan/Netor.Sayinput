using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.MossLiveRealtime.Tests;

/// <summary>
/// moss-live-realtime serve 帧层黑盒测试（05 §3–§4）：
/// 通过 stdin/stdout 二进制帧（1 字节类型 + 4 字节小端长度 + 载荷）验证
/// 启动 ProcessState 序列、SessionOpen → Ready、Ping → Pong。
/// 不建网络连接、不触发计费；子进程内部类型全部 internal，只观察线上字节。
/// </summary>
[TestClass]
public sealed partial class RealtimeSessionFrameTests
{
    /// <summary>帧头长度：1 字节类型 + 4 字节小端载荷长度（05 §3）。</summary>
    private const int HeaderLength = 5;

    /// <summary>下行 ProcessState（05 §4）。</summary>
    private const byte FrameProcessState = 0x90;

    /// <summary>上行 SessionOpen（05 §4）。</summary>
    private const byte FrameSessionOpen = 0x10;

    /// <summary>下行 Ready（05 §4）。</summary>
    private const byte FrameReady = 0x91;

    /// <summary>上行 Ping（05 §4，载荷为空）。</summary>
    private const byte FramePing = 0x18;

    /// <summary>下行 Pong（05 §4，载荷为空）。</summary>
    private const byte FramePong = 0x99;

    /// <summary>合法会话标识：32 位小写十六进制（05 §2）。</summary>
    private const string SessionId = "0123456789abcdef0123456789abcdef";

    /// <summary>
    /// serve 启动后应依次发两帧 0x90 ProcessState：
    /// 第一帧 state=warming，第二帧 state=ready（05 §3 进程级状态）。
    /// </summary>
    [TestMethod]
    public async Task Serve_StartsWith_WarmingThenReady()
    {
        using var probe = new ServeProbe();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var (type1, payload1) = await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        Assert.AreEqual(FrameProcessState, type1, "启动第一帧应为 0x90 ProcessState");
        using (var doc = JsonDocument.Parse(payload1))
        {
            Assert.AreEqual("warming", doc.RootElement.GetProperty("state").GetString());
        }

        var (type2, payload2) = await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        Assert.AreEqual(FrameProcessState, type2, "启动第二帧应为 0x90 ProcessState");
        using (var doc = JsonDocument.Parse(payload2))
        {
            Assert.AreEqual("ready", doc.RootElement.GetProperty("state").GetString());
        }
    }

    /// <summary>
    /// 进程 ready 后发送合法 0x10 SessionOpen，应收到 0x91 Ready：
    /// sessionId 原样回显、engine=moss-live-realtime、capabilities 两键均为 true（05 §4）。
    /// </summary>
    [TestMethod]
    public async Task SessionOpen_Valid_ReturnsReady()
    {
        using var probe = new ServeProbe();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // 读掉启动的两帧 ProcessState（warming / ready），进入会话交互。
        await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);

        await probe.WriteFrameAsync(FrameSessionOpen, SessionOpenJson(SessionId))
            .ConfigureAwait(false);

        var (type, payload) = await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        Assert.AreEqual(FrameReady, type, "合法 SessionOpen 应回 0x91 Ready");

        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        Assert.AreEqual(SessionId, root.GetProperty("sessionId").GetString(), "sessionId 应原样回显");
        Assert.AreEqual("moss-live-realtime", root.GetProperty("engine").GetString());

        var capabilities = root.GetProperty("capabilities");
        Assert.IsTrue(capabilities.GetProperty("inputAudio").GetBoolean(), "inputAudio 应为 true");
        Assert.IsTrue(capabilities.GetProperty("outputAudio").GetBoolean(), "outputAudio 应为 true");
    }

    /// <summary>
    /// 发送空载荷 0x18 Ping，应收到空载荷 0x99 Pong（05 §4，首版无周期保活）。
    /// </summary>
    [TestMethod]
    public async Task Ping_ReturnsPong()
    {
        using var probe = new ServeProbe();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        // 读掉启动的两帧 ProcessState（warming / ready）。
        await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);

        await probe.WriteFrameAsync(FramePing, []).ConfigureAwait(false);

        var (type, payload) = await probe.ReadFrameAsync(cts.Token).ConfigureAwait(false);
        Assert.AreEqual(FramePong, type, "Ping 应回 0x99 Pong");
        Assert.AreEqual(0, payload.Length, "Pong 载荷应为空");
    }

    /// <summary>
    /// 构造 0x10 SessionOpen 的 UTF-8 JSON 载荷（05 §4）：
    /// protocolVersion + sessionId + 协议默认 inputAudio 声明 + 空 tools 数组。
    /// </summary>
    private static byte[] SessionOpenJson(string sessionId, int version = 1)
    {
        var json =
            "{\"protocolVersion\":" + version +
            ",\"sessionId\":\"" + sessionId + "\"" +
            ",\"inputAudio\":{\"sampleRate\":16000,\"channels\":1,\"format\":\"pcm_s16le\",\"chunkMs\":20}" +
            ",\"tools\":[]}";
        return Encoding.UTF8.GetBytes(json);
    }

    /// <summary>
    /// 构造 0x11 InputAudio 二进制载荷（05 §4 AudioHeader + PCM）：
    /// 48 字节头 = 32 字节 ASCII sessionId + uint32 0 + uint32 0 + int64 -1（均小端），
    /// 后接 640 字节零 PCM（16 kHz 单声道 s16le 的 20 ms 静音帧）。
    /// </summary>
    private static byte[] InputAudioFrame(string sessionId)
    {
        var payload = new byte[48 + 640];
        Encoding.ASCII.GetBytes(sessionId, payload.AsSpan(0, 32));
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(32, 4), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(36, 4), 0);
        BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(40, 8), -1);
        // 其余 640 字节保持为零，即静音 PCM。
        return payload;
    }

    /// <summary>
    /// serve 子进程夹具：启动被测 exe（参数 serve），重定向三流（UTF-8 无 BOM），
    /// 提供帧级读写；Dispose 时整树 Kill 并限时等待退出，兜底吞异常。
    /// </summary>
    private sealed class ServeProbe : IDisposable
    {
        private readonly Process _process;
        private readonly Stream _stdin;
        private readonly Stream _stdout;

        /// <summary>供 partial 同类生命周期用例关闭 stdin 验证 EOF（仅测试内部使用）。</summary>
        internal Stream Stdin => _stdin;

        /// <summary>供 partial 同类生命周期用例等待退出与断言退出码（仅测试内部使用）。</summary>
        internal Process Process => _process;

        /// <summary>启动 serve 子进程（configPath 非 null 时以 --config 传入）；找不到可执行体时抛异常（须先构建被测工程）。</summary>
        public ServeProbe(string? configPath = null)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = FindExecutablePath(),
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            startInfo.ArgumentList.Add("serve");
            if (configPath is not null)
            {
                startInfo.ArgumentList.Add("--config");
                startInfo.ArgumentList.Add(configPath);
            }

            _process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("被测 serve 子进程未能启动");
            _stdin = _process.StandardInput.BaseStream;
            _stdout = _process.StandardOutput.BaseStream;
        }

        /// <summary>写一帧：1 字节类型 + 4 字节小端载荷长度 + 载荷，整帧写出后立即 Flush。</summary>
        public async Task WriteFrameAsync(byte type, byte[] payload)
        {
            var frame = new byte[HeaderLength + payload.Length];
            frame[0] = type;
            BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(1, 4), (uint)payload.Length);
            payload.CopyTo(frame.AsSpan(HeaderLength));

            await _stdin.WriteAsync(frame).ConfigureAwait(false);
            await _stdin.FlushAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// 读一帧：循环读满 5 字节头与载荷后返回 (类型, 载荷)；
        /// 管道提前关闭视为失败（EndOfStreamException），超时由调用方 ct 控制。
        /// </summary>
        public async Task<(byte Type, byte[] Payload)> ReadFrameAsync(CancellationToken ct)
        {
            var header = new byte[HeaderLength];
            await ReadExactlyAsync(header, ct).ConfigureAwait(false);

            var length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(1, 4));
            var payload = new byte[length];
            await ReadExactlyAsync(payload, ct).ConfigureAwait(false);
            return (header[0], payload);
        }

        /// <summary>循环读满整个缓冲区；读到 EOF 抛 EndOfStreamException。</summary>
        private async Task ReadExactlyAsync(byte[] buffer, CancellationToken ct)
        {
            var offset = 0;
            while (offset < buffer.Length)
            {
                var read = await _stdout
                    .ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct)
                    .ConfigureAwait(false);
                if (read == 0)
                {
                    throw new EndOfStreamException(
                        $"serve 子进程 stdout 提前关闭：还差 {buffer.Length - offset} 字节");
                }

                offset += read;
            }
        }

        public async Task WriteRawAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct)
        {
            await _stdin.WriteAsync(bytes, ct);
            await _stdin.FlushAsync(ct);
        }

        public async Task<int> FinishAsync(CancellationToken ct)
        {
            _stdin.Close();
            await _process.WaitForExitAsync(ct);
            return _process.ExitCode;
        }

        /// <summary>整树 Kill + 2 s 限时等待退出；一切异常兜底吞掉，不影响测试结论。</summary>
        public void Dispose()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                }

                _process.WaitForExit(2000);
            }
            catch
            {
                // 进程可能已自行退出或句柄失效，清理路径不抛异常。
            }
            finally
            {
                _process.Dispose();
            }
        }
    }

    /// <summary>
    /// 定位被测子进程可执行体：
    /// <c>src/providers/Netor.Sayinput.Providers.MossLiveRealtime/bin/&lt;Debug|Release&gt;/net10.0/MossLiveRealtime.exe</c>。
    /// 找不到时抛 <see cref="InvalidOperationException"/>（须先构建被测工程）。
    /// </summary>
    private static string FindExecutablePath()
    {
        var configuration = AppContext.BaseDirectory.Contains(
            Path.DirectorySeparatorChar + "Debug" + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase)
            ? "Debug"
            : "Release";

        var name = OperatingSystem.IsWindows() ? "MossLiveRealtime.exe" : "MossLiveRealtime";
        var path = Path.Combine(
            FindRepoRoot(),
            "src",
            "providers",
            "Netor.Sayinput.Providers.MossLiveRealtime",
            "bin",
            configuration,
            "net10.0",
            name);

        if (!File.Exists(path))
        {
            throw new InvalidOperationException("找不到被测子进程：" + path);
        }

        return path;
    }

    /// <summary>从测试输出目录向上找含 <c>src/Netor.Sayinput.slnx</c> 的仓库根。</summary>
    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "Netor.Sayinput.slnx")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new InvalidOperationException(
            "从 " + AppContext.BaseDirectory + " 向上找不到含 src/Netor.Sayinput.slnx 的仓库根");
    }
}