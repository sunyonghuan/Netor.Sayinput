using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>
/// 外部 llama-server 的探活、启动与单飞调用（06 §4）。
/// 只结束本进程自己拉起的子进程；已有健康实例复用，卸载时不杀掉。
/// </summary>
internal sealed class LlamaHttpSession : IAsyncDisposable
{
    private static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(300);

    private readonly AsrOptions _asr;
    private readonly PathResolver _paths;
    private readonly ILogger _logger;
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly SemaphoreSlim _load = new(1, 1);
    private readonly SemaphoreSlim _invoke = new(1, 1);
    private readonly object _stateGate = new();
    private EngineState _state = EngineState.Unloaded;
    private Process? _process;
    private bool _weStarted;
    private int _disposed;

    public LlamaHttpSession(AsrOptions asr, PolishOptions polish, PathResolver paths, ILogger logger)
    {
        _asr = asr;
        _paths = paths;
        _logger = logger;
        Loras = LoraMountPlan.Create(paths, polish);
        Prompts = new PolishPromptCatalog(LoraMountPlan.ResolveDirectory(paths, polish.LoraDir), logger);
    }

    public LoraMountPlan Loras { get; }

    public PolishPromptCatalog Prompts { get; }

    public EngineState State
    {
        get
        {
            lock (_stateGate)
            {
                return _state;
            }
        }
    }

    public async Task LoadAsync(CancellationToken ct)
    {
        await _load.WaitAsync(ct).ConfigureAwait(false);
        var startedByThisCall = false;
        try
        {
            if (State == EngineState.Ready && await IsHealthyAsync(ct).ConfigureAwait(false))
            {
                return;
            }

            SetState(EngineState.Loading);
            try
            {
                if (!await IsHealthyAsync(ct).ConfigureAwait(false))
                {
                    if (_weStarted)
                    {
                        KillProcess();
                    }

                    StartProcess();
                    startedByThisCall = true;
                    var deadline = DateTime.UtcNow + StartTimeout;
                    while (!await IsHealthyAsync(ct).ConfigureAwait(false))
                    {
                        if (_process is { HasExited: true })
                        {
                            throw new AsrLoadException($"llama-server 已退出，退出码 {_process.ExitCode}。");
                        }

                        if (DateTime.UtcNow >= deadline)
                        {
                            throw new AsrLoadException("llama-server 在 120 秒内未就绪。");
                        }

                        await Task.Delay(PollInterval, ct).ConfigureAwait(false);
                    }
                }

                SetState(EngineState.Ready);
                _logger.LogInformation("HTTP 推理已就绪，端口 {Port}。", _asr.HttpPort);
            }
            catch
            {
                if (startedByThisCall)
                {
                    KillProcess();
                }

                SetState(EngineState.Unloaded);
                throw;
            }
        }
        finally
        {
            _load.Release();
        }
    }

    public async Task UnloadAsync(CancellationToken ct)
    {
        await _load.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _invoke.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (_weStarted)
                {
                    KillProcess();
                }

                SetState(EngineState.Unloaded);
            }
            finally
            {
                _invoke.Release();
            }
        }
        finally
        {
            _load.Release();
        }
    }

    public async Task<LlamaCompletion> CompleteAsync(byte[] json, CancellationToken ct)
    {
        await _invoke.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (State != EngineState.Ready)
            {
                throw new AsrInferenceException("推理引擎未就绪。");
            }

            var started = Stopwatch.GetTimestamp();
            using var content = new ByteArrayContent(json);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var response = await _http.PostAsync(Endpoint("v1/chat/completions"), content, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new AsrInferenceException($"HTTP 推理失败，状态码 {(int)response.StatusCode}。");
            }

            var parsed = LlamaChatJson.Read(body);
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            return new LlamaCompletion(parsed.Text ?? string.Empty, TokenConfidence.FromLogprobs(parsed.Logprobs), elapsed);
        }
        catch (HttpRequestException ex)
        {
            SetState(EngineState.Faulted);
            throw new AsrInferenceException("HTTP 推理连接失败。", ex);
        }
        finally
        {
            _invoke.Release();
        }
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            await UnloadAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "释放 HTTP 推理会话失败。");
        }

        _http.Dispose();
        _load.Dispose();
        _invoke.Dispose();
    }

    private async Task<bool> IsHealthyAsync(CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(HealthTimeout);
            using var response = await _http.GetAsync(Endpoint("health"), timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    private void StartProcess()
    {
        if (_asr.HttpPort is < 1 or > 65535)
        {
            throw new AsrLoadException("HTTP 端口无效。");
        }

        if (string.IsNullOrWhiteSpace(_asr.HttpServerExecutable))
        {
            throw new AsrLoadException("未配置 llama-server，且 /health 未就绪。");
        }

        var exePath = _paths.ResolveInstall(_asr.HttpServerExecutable);
        var model = _paths.ResolveInstall(_asr.ModelPath);
        var mmproj = _paths.ResolveInstall(_asr.MmprojPath);
        if (!File.Exists(exePath) || !File.Exists(model) || !File.Exists(mmproj))
        {
            throw new AsrLoadException("llama-server、主模型或 mmproj 不存在。");
        }

        var start = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        Add(start, "-m", model);
        Add(start, "--mmproj", mmproj);
        Add(start, "--host", "127.0.0.1");
        Add(start, "--port", _asr.HttpPort.ToString(CultureInfo.InvariantCulture));
        Add(start, "-ngl", GpuLayers().ToString(CultureInfo.InvariantCulture));
        Add(start, "-c", _asr.ContextSize.ToString(CultureInfo.InvariantCulture));
        Add(start, "-np", "1");
        start.ArgumentList.Add("--no-webui");
        foreach (var lora in Loras.Files)
        {
            Add(start, "--lora", lora);
        }
        var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        try
        {
            if (!process.Start())
            {
                process.Dispose();
                throw new AsrLoadException("无法启动 llama-server。");
            }
        }
        catch (Exception ex) when (ex is not AsrLoadException)
        {
            process.Dispose();
            throw new AsrLoadException("无法启动 llama-server。", ex);
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _process = process;
        _weStarted = true;
        _logger.LogInformation("已启动 llama-server，端口 {Port}。", _asr.HttpPort);
    }

    private int GpuLayers() => _asr.Backend == ComputeBackend.Cpu ? 0 : _asr.GpuLayers;

    private static void Add(ProcessStartInfo start, string name, string value)
    {
        start.ArgumentList.Add(name);
        start.ArgumentList.Add(value);
    }

    private void KillProcess()
    {
        var process = _process;
        _process = null;
        _weStarted = false;
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "结束 llama-server 失败。");
        }
        finally
        {
            process.Dispose();
        }
    }

    private Uri Endpoint(string relative) => new($"http://127.0.0.1:{_asr.HttpPort}/{relative}");

    private void SetState(EngineState state)
    {
        lock (_stateGate)
        {
            _state = state;
        }
    }
}

/// <summary>一次 HTTP 补全的正文、置信度与耗时。正文可能仍带转写前缀。</summary>
internal readonly record struct LlamaCompletion(string Text, double? Confidence, double ElapsedMs);
