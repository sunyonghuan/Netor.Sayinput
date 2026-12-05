using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 转写过程中的未定稿文本出口（04 §4.2.2）。实现方不得把预览文本当作可提交结果。
/// <para>
/// 两个方法都必须是轻量同步调用：调用点在转写循环内，与 <c>AudioBlock</c> 同一约束，
/// 不得在这里等 IO、等锁超时或切线程。
/// </para>
/// </summary>
public interface ITranscriptionPreviewSink
{
    /// <summary>覆盖当前未定稿文本。空预览表示本段暂无草稿。</summary>
    void Publish(TranscriptionPreview preview);

    /// <summary>结束本段预览并清空未定稿文本。文本已落缓冲时由缓冲侧原子完成，不重复调用。</summary>
    void Complete();
}
