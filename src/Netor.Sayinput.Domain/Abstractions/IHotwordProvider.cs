using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>热词来源（04 §2.5）。合成优先级由 <c>IBiasComposer</c> 决定。</summary>
public interface IHotwordProvider
{
    /// <summary>屏幕、静态术语与历史热词。命令词由调用方从配置读取。</summary>
    HotwordSnapshot Capture();

    /// <summary>按当前快照给出已合成的偏置词。</summary>
    Task<IReadOnlyList<string>> GetBiasTermsAsync(CancellationToken ct);

    /// <summary>记录一次真正发送的文本，供历史学习。</summary>
    void RecordSent(string text);

    /// <summary>休眠期整理历史热词。实现不得为此加载模型。</summary>
    Task DistillAsync(Func<bool> shouldContinue, CancellationToken ct);
}
