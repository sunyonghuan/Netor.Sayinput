using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>热词来源（04 §2.5）。合成优先级由 <c>IBiasComposer</c> 决定。</summary>
public interface IHotwordProvider
{
    /// <summary>屏幕、静态术语与历史热词。命令词由调用方从配置读取。不读界面。</summary>
    HotwordSnapshot Capture();

    /// <summary>按间隔更新屏幕词。界面没变或引擎未就绪时不调模型，失败时屏幕词为空。</summary>
    Task RefreshScreenAsync(CancellationToken ct);

    /// <summary>先更新屏幕词，再按当前快照给出已合成的偏置词。</summary>
    Task<IReadOnlyList<string>> GetBiasTermsAsync(CancellationToken ct);

    /// <summary>记下一次已经成功回填的文本。新词要等休眠整理后才进入偏置。</summary>
    void RecordSent(string text);

    /// <summary>休眠时把待整理文本收成历史热词。实现不得为此加载模型。</summary>
    Task DistillAsync(Func<bool> shouldContinue, CancellationToken ct);
}
