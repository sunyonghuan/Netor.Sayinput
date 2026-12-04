using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Events;

public sealed record InjectSucceededEvent(string RequestId) : PipelineEvent
{
    // 成功必须把「已复制到剪贴板」一并清掉，否则下一句失败时面板会错报上一句的状态。
    public override AppStateSnapshot Apply(AppStateSnapshot snapshot) =>
        snapshot with { OutputFailure = null, OutputCopiedToClipboard = false };
}
