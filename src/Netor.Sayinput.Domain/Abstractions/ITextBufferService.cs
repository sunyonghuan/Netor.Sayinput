using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 三段文本缓冲。公开方法线程安全。整理走注入的引擎，本接口不碰模型生命周期（04 §3.5）。
/// </summary>
public interface ITextBufferService
{
    /// <summary>追加一句未整理文本。</summary>
    void Add(string text);

    /// <summary>触发全文整理。</summary>
    Task<PolishAttempt> PolishAsync(PolishMode mode, CancellationToken ct);

    /// <summary>最终文本：定稿 + 手改 + 未整理队列。</summary>
    string GetFinalText();

    /// <summary>回填前整理并取出文本。enterAfterwards 只留给调用方，缓冲不回填。</summary>
    Task<FlushResult> FlushAsync(bool enterAfterwards, CancellationToken ct);

    /// <summary>弹出最后一句。没有内容时返回 null。</summary>
    UndoResult? Undo();

    /// <summary>删除末尾一个 Unicode 文本元素。</summary>
    bool DeleteLastCharacter();

    void Clear();

    void ReplaceAll(string text);

    /// <summary>进入编辑态并暂停整理。释放时若未保存则视为取消。</summary>
    IDisposable BeginEdit();

    PanelSnapshot Snapshot();
}
