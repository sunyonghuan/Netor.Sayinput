using LLama;
using LLama.Common;
using LLama.Native;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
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
        ActiveBackend = backend;
        var parameters = new ModelParams(modelPath)
        {
            ContextSize = (uint)Math.Max(1, _asr.ContextSize),
            GpuLayerCount = backend == ComputeBackend.Cpu ? 0 : Math.Max(0, _asr.GpuLayers),
            SeqMax = 1,
            Threads = Math.Max(1, Environment.ProcessorCount),
        };

        ct.ThrowIfCancellationRequested();
        var weights = LLamaWeights.LoadFromFile(parameters);
        var mtmdParams = MtmdContextParams.Default();
        mtmdParams.UseGpu = backend != ComputeBackend.Cpu;
        mtmdParams.NThreads = Math.Max(1, Environment.ProcessorCount);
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
}
