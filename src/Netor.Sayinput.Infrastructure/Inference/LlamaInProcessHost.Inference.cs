using System.Diagnostics;
using System.Text;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>推理执行部分：mtmd 转写、文本生成、LoRA scale 切换与上下文清理。</summary>
public sealed partial class LlamaInProcessHost
{
    private HostedInferenceResult Generate(InferenceRequest request, CancellationToken ct)
    {
        var started = Stopwatch.StartNew();
        try
        {
            var text = request switch
            {
                TranscribeRequest transcribe => GenerateAudio(transcribe, ct),
                TextRequest textRequest => GeneratePurpose(textRequest, ct),
                _ => throw new AsrInferenceException("不认识的推理请求。"),
            };
            return new HostedInferenceResult(text, null, started.Elapsed.TotalMilliseconds);
        }
        finally
        {
            ClearContext();
        }
    }

    private string GeneratePurpose(TextRequest request, CancellationToken ct)
    {
        var plan = _plan ?? throw new AsrInferenceException("LoRA 挂载计划不存在。");
        var scales = request.Purpose == InferencePurpose.Extract && plan.ExtractId is null && plan.PolishId is not null
            ? plan.For(InferencePurpose.Polish)
            : plan.For(request.Purpose);
        ApplyScales(scales);
        var maxTokens = request.MaxTokens > 0 ? request.MaxTokens : 256;
        return GenerateText(FormatText(request.Prompt), maxTokens, ct);
    }

    private string GenerateAudio(TranscribeRequest request, CancellationToken ct)
    {
        if (request.Samples.Length == 0)
        {
            throw new AsrInferenceException("没有可转写的音频。");
        }

        var plan = _plan ?? throw new AsrInferenceException("LoRA 挂载计划不存在。");
        ApplyScales(plan.AllZero());
        var mtmd = _mtmd ?? throw new AsrInferenceException("mmproj 还没加载。");
        var samples = Resample(request.Samples, 16000, _audioSampleRate);
        var wav = Pcm16Wav.Encode(samples, _audioSampleRate);
        var embed = mtmd.LoadMedia(wav) ?? throw new AsrInferenceException("音频没能送进 mtmd。");
        try
        {
            var context = _context ?? throw new AsrInferenceException("推理上下文还没加载。");
            var executor = new InteractiveExecutor(context, mtmd, _logger);
            executor.Embeds.Add(embed);
            var language = string.IsNullOrWhiteSpace(_asr.Language) ? "Chinese" : _asr.Language.Trim();
            var prompt = FormatChat(request.BiasContext ?? string.Empty, _mediaMarker)
                + "language " + language + "<asr_text>";
            return RunExecutor(executor, prompt, 512, ct);
        }
        finally
        {
            mtmd.ClearMedia();
        }
    }

    private string GenerateText(string prompt, int maxTokens, CancellationToken ct)
    {
        var context = _context ?? throw new AsrInferenceException("推理上下文还没加载。");
        var executor = new InteractiveExecutor(context, _logger);
        return RunExecutor(executor, prompt, maxTokens, ct);
    }

    private string RunExecutor(InteractiveExecutor executor, string prompt, int maxTokens, CancellationToken ct)
    {
        using var sampling = new DefaultSamplingPipeline
        {
            Temperature = 0,
            TopK = 1,
        };
        var inference = new InferenceParams
        {
            MaxTokens = maxTokens,
            SamplingPipeline = sampling,
            AntiPrompts = new List<string> { "<|im_end|>" },
        };
        var text = new StringBuilder();
        var enumerator = executor.InferAsync(prompt, inference, ct).GetAsyncEnumerator(ct);
        try
        {
            while (enumerator.MoveNextAsync().AsTask().GetAwaiter().GetResult())
            {
                ct.ThrowIfCancellationRequested();
                text.Append(enumerator.Current);
            }
        }
        finally
        {
            enumerator.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        return text.ToString();
    }

    private string FormatText(string prompt)
    {
        return FormatChat(string.Empty, prompt ?? string.Empty);
    }

    private string FormatChat(string system, string user)
    {
        var weights = _weights ?? throw new AsrInferenceException("主模型还没加载。");
        var template = new LLamaTemplate(weights)
        {
            AddAssistant = true,
        };
        template.Add("system", system ?? string.Empty);
        template.Add("user", user ?? string.Empty);
        return LLamaTemplate.Encoding.GetString(template.Apply());
    }

    private void ApplyScales(IReadOnlyList<LoraScale> scales)
    {
        if (_adapters.Length == 0)
        {
            return;
        }

        var context = _context ?? throw new AsrInferenceException("推理上下文还没加载。");
        var pairs = new (LoraAdapter Adapter, float Scale)[_adapters.Length];
        for (var i = 0; i < pairs.Length; i++)
        {
            var scale = 0f;
            for (var j = 0; j < scales.Count; j++)
            {
                if (scales[j].Id == i)
                {
                    scale = (float)scales[j].Scale;
                    break;
                }
            }

            pairs[i] = (_adapters[i], scale);
        }

        context.NativeHandle.SetLoraAdapters(pairs);
    }

    private void ClearContext()
    {
        _context?.NativeHandle.MemoryClear(data: true);
    }

    private void ReleaseCore()
    {
        LLamaContext? context;
        MtmdWeights? mtmd;
        LLamaWeights? weights;
        lock (_gate)
        {
            context = _context;
            mtmd = _mtmd;
            weights = _weights;
            _context = null;
            _mtmd = null;
            _weights = null;
            _plan = null;
            _adapters = [];
            ActiveBackend = null;
            ActiveDetail = "";
        }

        BackendChanged?.Invoke(this, EventArgs.Empty);

        // LoRA 指针随主模型释放，这里不再单独 Unload，避免重复释放。
        context?.Dispose();
        mtmd?.Dispose();
        weights?.Dispose();
    }

    private static ReadOnlyMemory<float> Resample(ReadOnlyMemory<float> samples, int fromRate, int toRate)
    {
        if (fromRate == toRate || samples.Length == 0)
        {
            return samples;
        }

        var outCount = (int)Math.Max(1, (long)samples.Length * toRate / fromRate);
        var output = new float[outCount];
        var source = samples.Span;
        var last = source.Length - 1;
        for (var i = 0; i < outCount; i++)
        {
            var position = (double)i * last / Math.Max(1, outCount - 1);
            var mix = (float)(position - (int)position);
            var left = (int)position;
            var right = Math.Min(last, left + 1);
            output[i] = source[left] + ((source[right] - source[left]) * mix);
        }

        return output;
    }
}
