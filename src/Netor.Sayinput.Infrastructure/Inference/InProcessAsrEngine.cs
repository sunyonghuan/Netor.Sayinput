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
            throw new AsrInferenceException("转写结果为空。");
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
