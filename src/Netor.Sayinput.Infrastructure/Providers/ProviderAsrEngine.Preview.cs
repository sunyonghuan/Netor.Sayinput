using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// <see cref="ProviderAsrEngine"/> 的实时预览部分（04 §4.2.2、语音识别/策划/01 §7.2–§7.3）。
/// <para>
/// 单独成 partial 文件：转发与降级是「如何把 Partial 变成草稿」的规则，
/// 与主流程里的回落、重试、重连无关，混在一起会让主文件越过 400 行上限（AT-07）。
/// </para>
/// </summary>
public sealed partial class ProviderAsrEngine
{
    /// <summary>
    /// 本段是否启用预览。三个条件缺一不可：注入了 Sink（用户开了 <c>asr.streamingPreview</c>）、
    /// 供应商声明 <c>streaming=true</c>、且 <c>partial≠none</c>。
    /// 全程不看 <c>providerId</c>（硬约束 3、FR-ASR-13）。
    /// </summary>
    private ITranscriptionPreviewSink? ResolvePreview(ProviderDescriptor? provider)
    {
        if (_preview is null || provider is null)
        {
            return null;
        }

        if (!provider.Capabilities.Streaming || provider.Capabilities.Partial == PartialMode.None)
        {
            return null;
        }

        lock (_previewGate)
        {
            return _previewUnavailable.Contains(provider.Id) ? null : _preview;
        }
    }

    /// <summary>
    /// 把一条快照推给预览出口。<paramref name="draft"/> 为空表示本段已出终稿，只更新前缀。
    /// <para>
    /// 供应商快照是覆盖式的，所以直接整条替换 <c>Draft</c>，绝不与上一条拼接。
    /// </para>
    /// </summary>
    private static void PublishDraft(
        ITranscriptionPreviewSink? preview,
        List<string> finals,
        int segmentId,
        string draft) =>
        preview?.Publish(new TranscriptionPreview
        {
            Commit = string.Concat(finals),
            Draft = draft,
            SegmentId = segmentId,
        });

    /// <summary>
    /// 声明了流式却一条 Partial 都没给：记 Warning 一次，并在本进程内停用该供应商的预览，
    /// 避免每段都白等一轮（04 §4.2.2）。重载配置或重启进程后重新尝试。
    /// </summary>
    private void MarkPreviewUnavailable(string providerId)
    {
        bool added;
        lock (_previewGate)
        {
            added = _previewUnavailable.Add(providerId);
        }

        if (!added)
        {
            return;
        }

        _logger.LogWarning(
            "供应商 {Id} 在 manifest 里声明了 capabilities.streaming，但整段转写期间没有任何 Partial；" +
            "已停止为其尝试实时预览（终稿不受影响）。",
            providerId);
    }
}
