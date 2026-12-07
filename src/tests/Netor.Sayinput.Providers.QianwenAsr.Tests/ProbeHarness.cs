using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Netor.Sayinput.Providers.QianwenAsr.Tests;

/// <summary>
/// 按 03 契约黑盒驱动 <c>provider serve</c>，只验帧层与状态机。
/// 需要真实上游的用例一律不给可达地址，避免触发计费调用。
/// </summary>
internal sealed class ProbeHarness : IAsyncDisposable
{
    private const int HeaderLength = 5;

    private readonly Process _process;
    private readonly Stream _stdin;
    private readonly Stream _stdout;
    private readonly List<string> _stderr = [];

    private ProbeHarness(Process process)
    {
        _process = process;
        _stdin = process.StandardInput.BaseStream;
        _stdout = process.StandardOutput.BaseStream;
        _ = Task.Run(PumpStderrAsync);
    }

    /// <summary>子进程 stderr 累计内容，用于断言诊断与脱敏。</summary>
    public IReadOnlyList<string> Stderr
    {
        get
        {
            lock (_stderr)
            {
                return [.. _stderr];
            }
        }
    }

    public static ProbeHarness Start(string? configPath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ProviderLocator.ExecutablePath(),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        startInfo.ArgumentList.Add("serve");
        if (!string.IsNullOrEmpty(configPath))
        {
            startInfo.ArgumentList.Add("--config");
            startInfo.ArgumentList.Add(configPath);
        }

        var process = Process.Start(startInfo) ?? throw new InvalidOperationException("子进程未能启动");
        process.StandardInput.AutoFlush = true;
        return new ProbeHarness(process);
    }

    /// <summary>构造 <c>SessionStart</c> 载荷（03 §5.2），参数可按用例改写。</summary>
    public static object SessionStart(
        string sessionId = "0123456789abcdef",
        int protocolVersion = 2,
        int sampleRate = 16000,
        int channels = 1,
        int chunkMs = 40,
        string format = "pcm_s16le",
        IReadOnlyList<string>? hotwords = null) => new
        {
            protocolVersion,
            sessionId,
            audio = new { sampleRate, channels, format, chunkMs },
            language = "zh",
            hotwords,
        };

    /// <summary>
    /// 读一帧。<paramref name="timeout"/> 内无完整帧抛 <see cref="TimeoutException"/>；
    /// stdout 已结束返回 null。
    /// </summary>
    public async Task<(byte Type, byte[] Payload)?> ReadFrameAsync(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);

        try
        {
            var header = new byte[HeaderLength];
            await ReadExactlyAsync(header, cts.Token).ConfigureAwait(false);

            var length = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(1));
            var payload = length == 0 ? [] : new byte[length];

            if (length > 0)
            {
                await ReadExactlyAsync(payload, cts.Token).ConfigureAwait(false);
            }

            return (header[0], payload);
        }
        catch (EndOfStreamException)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException($"等待帧超时（{timeout.TotalMilliseconds} ms）");
        }
    }

    /// <summary>读到指定类型的帧，跳过其余帧。超时或流结束返回 null。</summary>
    public async Task<byte[]?> ReadUntilAsync(byte expectedType, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (true)
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return null;
            }

            (byte Type, byte[] Payload)? frame;
            try
            {
                frame = await ReadFrameAsync(remaining).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return null;
            }

            if (frame is null)
            {
                return null;
            }

            if (frame.Value.Type == expectedType)
            {
                return frame.Value.Payload;
            }
        }
    }

    public Task SendJsonAsync(byte type, object value) =>
        WriteFrameAsync(_stdin, type, JsonSerializer.SerializeToUtf8Bytes(value));

    public Task SendFrameAsync(byte type, ReadOnlyMemory<byte> payload) => WriteFrameAsync(_stdin, type, payload);

    /// <summary>关闭 stdin 表示不再有输入，用于验证子进程自行退出（03 §2）。</summary>
    public void CloseStdin()
    {
        try
        {
            _stdin.Close();
        }
        catch (IOException)
        {
            // 已关闭。
        }
    }

    public static async Task WriteFrameAsync(Stream output, byte type, ReadOnlyMemory<byte> payload)
    {
        var frame = new byte[HeaderLength + payload.Length];
        frame[0] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(1), (uint)payload.Length);
        payload.Span.CopyTo(frame.AsSpan(HeaderLength));

        await output.WriteAsync(frame).ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);
    }

    private async Task ReadExactlyAsync(byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await _stdout.ReadAsync(buffer.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new EndOfStreamException("子进程 stdout 已结束");
            }

            offset += read;
        }
    }

    private async Task PumpStderrAsync()
    {
        try
        {
            while (await _process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                lock (_stderr)
                {
                    _stderr.Add(line);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // 进程退出时的正常中断。
        }
    }

    public async ValueTask DisposeAsync()
    {
        CloseStdin();

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await _process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 收尾超时：下面强杀。
        }

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // 已退出。
        }

        _process.Dispose();
    }
}

/// <summary>定位被测子进程可执行体（<c>src/providers/Netor.Sayinput.Providers.QianwenAsr/bin/&lt;cfg&gt;/net10.0/</c>）。</summary>
internal static class ProviderLocator
{
    private static readonly string RepoRoot = FindRepoRoot();

    public static string ExecutablePath()
    {
        var configuration = AppContext.BaseDirectory.Contains(
            Path.DirectorySeparatorChar + "Debug" + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase)
            ? "Debug"
            : "Release";

        var name = OperatingSystem.IsWindows() ? "QianwenAsr.exe" : "QianwenAsr";
        var path = Path.Combine(
            RepoRoot,
            "src",
            "providers",
            "Netor.Sayinput.Providers.QianwenAsr",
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

        return AppContext.BaseDirectory;
    }
}

/// <summary>构造临时配置文件。默认给出不可达地址，避免测试触发真实计费调用。</summary>
internal sealed class ConfigFile : IDisposable
{
    private ConfigFile(string filePath) => FilePath = filePath;

    /// <summary>配置文件的绝对路径。</summary>
    public string FilePath { get; }

    /// <summary>写一份配置。传 <c>null</c> 表示省略该键，便于构造缺键场景。</summary>
    public static ConfigFile Write(
        string? endpoint = "wss://127.0.0.1:9/inference",
        string? apiKey = "sk-test-not-a-real-key",
        string? model = "qwen-audio-3.1-asr-flash-message",
        int? drainTimeoutMs = 800,
        string? language = null,
        bool? trace = null) =>
        WriteContent(Build(endpoint, apiKey, model, drainTimeoutMs, language, trace));

    /// <summary>写一份原始文本（用于损坏 JSON 场景）。</summary>
    public static ConfigFile WriteRaw(string content) => WriteContent(content);

    private static string Build(
        string? endpoint,
        string? apiKey,
        string? model,
        int? drainTimeoutMs,
        string? language,
        bool? trace)
    {
        var payload = new Dictionary<string, object>();

        if (endpoint is not null)
        {
            payload["endpoint"] = endpoint;
        }

        if (apiKey is not null)
        {
            payload["apiKey"] = apiKey;
        }

        if (model is not null)
        {
            payload["model"] = model;
        }

        if (drainTimeoutMs is not null)
        {
            payload["drainTimeoutMs"] = drainTimeoutMs.Value;
        }

        if (language is not null)
        {
            payload["language"] = language;
        }

        if (trace is not null)
        {
            payload["traceUpstream"] = trace.Value;
        }

        return JsonSerializer.Serialize(payload);
    }

    private static ConfigFile WriteContent(string content)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "sayinput-qianwen-asr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        var filePath = Path.Combine(directory, "config.json");
        File.WriteAllText(filePath, content, new UTF8Encoding(false));
        return new ConfigFile(filePath);
    }

    public void Dispose()
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (directory is not null && Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
