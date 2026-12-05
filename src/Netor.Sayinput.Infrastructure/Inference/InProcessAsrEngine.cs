using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Logic;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>
/// 进程内转写（04 §4.1）。委托共享的 <see cref="IInferenceHost"/>，不自己加载第二份权重。
/// </summary>
public sealed class InProcessAsrEngine : IAsrEngine
{
    private readonly IInferenceHost _host;
    private readonly AsrOptions _asr;

    public InProcessAsrEngine(IInferenceHost host, AsrOptions asr)
    {
        _host = host;
        _asr = asr;
    }

    public EngineState State => _host.State;

    public Task WarmupAsync(CancellationToken ct) => _host.LoadAsync(ct);

    public Task UnloadAsync(CancellationToken ct) => _host.UnloadAsync(ct);

    public async Task<TranscriptionResult> TranscribeAsync(
        ReadOnlyMemory<float> samples,
        string biasContext,
        CancellationToken ct)
    {
        if (samples.Length == 0)
        {
            throw new AsrInferenceException("没有可转写的音频。");
        }

        var language = string.IsNullOrWhiteSpace(_asr.Language) ? "Chinese" : _asr.Language.Trim();
        var result = await _host.InvokeAsync(new TranscribeRequest(samples, biasContext ?? string.Empty), ct)
            .ConfigureAwait(false);
        var text = AsrPrefill.Strip(result.Text ?? string.Empty, language).Trim();
        if (text.Length == 0)
        {
            // 用独立异常类型表达「这段没听到字」，让上层归到「无语音」而不是「引擎故障」。
            // IAsrEngine 契约规定入参是 16 kHz 单声道，时长直接按该采样率算。
            throw new AsrEmptyResultException(samples.Length / 16000d);
        }

        return new TranscriptionResult
        {
            Text = text,
            Confidence = result.Confidence,
            ElapsedMs = result.ElapsedMs,
        };
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();
}
