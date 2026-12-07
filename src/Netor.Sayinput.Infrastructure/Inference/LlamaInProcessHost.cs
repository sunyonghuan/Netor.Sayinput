using System.Runtime.InteropServices;
using System.Text;
using LLama;
using LLama.Common;
using LLama.Exceptions;
using LLama.Native;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>
/// 进程内 GGUF 宿主（06 §3）。一份主权重、一份 mmproj、按 id 序挂上的 LoRA，转写和整理共用。
/// LLamaSharp 0.30.0 的 <see cref="InteractiveExecutor"/> 不返回 token logprob，置信度因此为 null。
/// </summary>
public sealed partial class LlamaInProcessHost : IInferenceHost
{
    private readonly AsrOptions _asr;
    private readonly PolishOptions _polish;
    private readonly PathResolver _paths;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _load = new(1, 1);
    private readonly SemaphoreSlim _invoke = new(1, 1);
    private readonly object _gate = new();

    private LLamaWeights? _weights;
    private LLamaContext? _context;
    private MtmdWeights? _mtmd;
    private LoraAdapter[] _adapters = [];
    private LoraMountPlan? _plan;
    private string _mediaMarker = "<media>";
    private int _audioSampleRate = 16000;
    private int _disposed;

    public LlamaInProcessHost(AsrOptions asr, PolishOptions polish, PathResolver paths, ILogger logger)
    {
        _asr = asr;
        _polish = polish;
        _paths = paths;
        _logger = logger;
    }

    public EngineState State { get; private set; } = EngineState.Unloaded;

    /// <summary>DryRun 成功后实际采用的后端。未加载时没有值。</summary>
    public ComputeBackend? ActiveBackend { get; private set; }

    /// <summary>实际生效的设备、显卡层数和线程数。</summary>
    public string ActiveDetail { get; private set; } = "";

    public event EventHandler? BackendChanged;

    public async Task LoadAsync(CancellationToken ct)
    {
        if (State == EngineState.Ready)
        {
            return;
        }

        await _load.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (State == EngineState.Ready)
            {
                return;
            }

            State = EngineState.Loading;
            try
            {
                await Task.Run(() => LoadCore(ct), ct).ConfigureAwait(false);
                State = EngineState.Ready;
                BackendChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (OperationCanceledException)
            {
                ReleaseCore();
                State = EngineState.Unloaded;
                throw;
            }
            catch (Exception ex) when (ex is not AsrLoadException)
            {
                ReleaseCore();
                State = EngineState.Unloaded;
                throw new AsrLoadException("进程内模型加载失败。", ex);
            }
            catch
            {
                ReleaseCore();
                State = EngineState.Unloaded;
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
        await _invoke.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _load.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ReleaseCore();
                State = EngineState.Unloaded;
            }
            finally
            {
                _load.Release();
            }
        }
        finally
        {
            _invoke.Release();
        }
    }

    public async Task<HostedInferenceResult> InvokeAsync(InferenceRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (State != EngineState.Ready)
        {
            throw new AsrInferenceException("进程内模型还没加载。");
        }

        await _invoke.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (State != EngineState.Ready)
            {
                throw new AsrInferenceException("进程内模型还没加载。");
            }

            return await Task.Run(() => Generate(request, ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AsrInferenceException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AsrInferenceException("进程内推理失败。", ex);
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

        await UnloadAsync(CancellationToken.None).ConfigureAwait(false);
        _load.Dispose();
        _invoke.Dispose();
    }

    private void LoadCore(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        // 线上版不随包带 runtimes/。先给一句人能看懂的话，而不是让下面的
        // LlamaNativeBackend.Select 报「没有可用的 LLamaSharp 本机库」。
        if (!LocalRuntimeCatalog.HasLocalInference(_paths.InstallDirectory))
        {
            throw new AsrLoadException(LocalRuntimeCatalog.MissingRuntimeMessage());
        }

        var modelPath = _paths.ResolveInstall(_asr.ModelPath);
        var mmprojPath = _paths.ResolveInstall(_asr.MmprojPath);
        if (!File.Exists(modelPath))
        {
            throw new AsrLoadException("找不到主模型：" + modelPath);
        }

        if (!File.Exists(mmprojPath))
        {
            throw new AsrLoadException("找不到 mmproj：" + mmprojPath);
        }

        var backend = LlamaNativeBackend.Select(_asr.Backend, _logger);
        EnsureGpuCanRun(backend, _asr.DeviceId);
        var cpuThreads = backend == ComputeBackend.Cpu
            ? _asr.CpuThreads > 0 ? Math.Clamp(_asr.CpuThreads, 1, Environment.ProcessorCount) : Environment.ProcessorCount
            : Math.Min(4, Math.Max(1, Environment.ProcessorCount));
        var gpuLayers = backend == ComputeBackend.Cpu ? 0 : Math.Max(0, _asr.GpuLayers);
        if (backend != ComputeBackend.Cpu && gpuLayers == 0)
        {
            throw new AsrLoadException("已选择显卡加速，但显卡层数为 0，模型会全部留在 CPU。已停止加载。");
        }

        var parameters = new ModelParams(modelPath)
        {
            ContextSize = (uint)Math.Max(1, _asr.ContextSize),
            GpuLayerCount = gpuLayers,
            SeqMax = 1,
            Threads = Math.Max(1, cpuThreads),
            BatchThreads = Math.Max(1, cpuThreads),
        };
        if (backend is ComputeBackend.Cuda or ComputeBackend.Vulkan && !string.IsNullOrWhiteSpace(_asr.DeviceId))
        {
            parameters.Devices = [_asr.DeviceId];
        }

        ct.ThrowIfCancellationRequested();
        var offloadNote = new StringBuilder();
        NativeLogConfig.llama_log_set((NativeLogConfig.LLamaLogCallback)((_, message) =>
        {
            if (message.Contains("offload", StringComparison.OrdinalIgnoreCase))
            {
                lock (offloadNote)
                {
                    offloadNote.Append(message);
                }
            }
        }));
        LLamaWeights weights;
        try
        {
            weights = LLamaWeights.LoadFromFile(parameters);
        }
        catch (UnknownDeviceException ex)
        {
            throw new AsrLoadException($"找不到显卡 {ex.RequestedDevice}。可用：{string.Join("、", ex.AvailableDevices)}。", ex);
        }
        finally
        {
            NativeLogConfig.llama_log_set(_logger);
        }

        var note = offloadNote.ToString().Replace('\n', ' ').Trim();
        if (backend != ComputeBackend.Cpu
            && (note.Contains("offloaded 0/", StringComparison.OrdinalIgnoreCase)
                || note.Contains("offloading 0 ", StringComparison.OrdinalIgnoreCase)))
        {
            weights.Dispose();
            throw new AsrLoadException("显卡库已加载，但模型层没有放到显卡，计算仍会留在 CPU。已停止加载。" + note);
        }

        var mtmdParams = MtmdContextParams.Default();
        mtmdParams.UseGpu = backend != ComputeBackend.Cpu;
        mtmdParams.NThreads = Math.Max(1, cpuThreads);
        MtmdWeights? mtmd = null;
        LLamaContext? context = null;
        var assigned = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            mtmd = MtmdWeights.LoadFromFile(mmprojPath, weights, mtmdParams);
            if (!mtmd.SupportsAudio)
            {
                throw new AsrLoadException("这份 mmproj 不支持音频，进程内转写无法使用。");
            }

            context = weights.CreateContext(parameters, _logger);
            var plan = LoraMountPlan.Create(_paths, _polish);
            var adapters = new LoraAdapter[plan.Files.Count];
            for (var i = 0; i < plan.Files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                adapters[i] = weights.NativeHandle.LoadLoraFromFile(plan.Files[i]);
            }

            lock (_gate)
            {
                _weights = weights;
                _mtmd = mtmd;
                _context = context;
                _plan = plan;
                _adapters = adapters;
                _mediaMarker = string.IsNullOrEmpty(mtmdParams.MediaMarker)
                    ? NativeApi.MtmdDefaultMarker() ?? "<media>"
                    : mtmdParams.MediaMarker;
                _audioSampleRate = mtmd.SampleRate > 0 ? mtmd.SampleRate : 16000;
            }

            assigned = true;
            ApplyScales(plan.AllZero());
            WarmupKernels(ct);
            ActiveBackend = backend;
            ActiveDetail = $"设备 {parameters.Devices?.FirstOrDefault() ?? "后端默认"}，显卡层数 {parameters.GpuLayerCount}，线程 {cpuThreads}。{note}";
            _logger.LogInformation("推理设备选择 {Device}，计算线程 {Threads}，显卡层数 {Layers}。{Note}", parameters.Devices?.FirstOrDefault() ?? "后端默认", cpuThreads, parameters.GpuLayerCount, note);
            _logger.LogInformation(
                "进程内模型已加载。后端 {Backend}，上下文 {Context}，LoRA {LoraCount}，音频采样率 {SampleRate}。",
                backend,
                parameters.ContextSize,
                adapters.Length,
                _audioSampleRate);
        }
        catch
        {
            if (assigned)
            {
                ReleaseCore();
            }
            else
            {
                context?.Dispose();
                mtmd?.Dispose();
                weights.Dispose();
            }

            throw;
        }
    }

    private void WarmupKernels(CancellationToken ct)
    {
        _ = GenerateText(FormatText("."), maxTokens: 1, ct);
        ClearContext();
    }


    private static void EnsureGpuCanRun(ComputeBackend backend, string? deviceId)
    {
        if (backend == ComputeBackend.Cpu)
        {
            return;
        }

        if (!NativeApi.llama_supports_gpu_offload())
        {
            throw new AsrLoadException(
                $"已选择 {backend} 加速，但实际加载的本机库不支持 GPU offload。通常是因为缺少 CUDA 运行时（cudart64/cublas64），LLamaSharp 退回了 CPU 库。已停止加载，不会改用 CPU。请在设置页改用 Vulkan 或 Auto。");
        }

        var prefix = backend == ComputeBackend.Cuda ? "CUDA" : "Vulkan";
        var names = DeviceNames();
        var matches = names.Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0)
        {
            throw new AsrLoadException($"已选择 {backend}，但没有可用的 {prefix} 设备。已停止加载，不会改用 CPU。当前设备：{string.Join("、", names)}。");
        }

        if (!string.IsNullOrWhiteSpace(deviceId)
            && !matches.Contains(deviceId, StringComparer.OrdinalIgnoreCase))
        {
            throw new AsrLoadException($"找不到显卡 {deviceId}。可用设备：{string.Join("、", matches)}。");
        }
    }

    private static string[] DeviceNames()
    {
        var count = NativeApi.ggml_backend_dev_count();
        var names = new List<string>();
        for (nuint i = 0; i < count; i++)
        {
            var name = Marshal.PtrToStringUTF8(NativeApi.ggml_backend_dev_name(NativeApi.ggml_backend_dev_get(i)));
            if (!string.IsNullOrWhiteSpace(name))
            {
                names.Add(name);
            }
        }

        return names.Count == 0 ? ["无"] : names.ToArray();
    }

}
