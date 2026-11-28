namespace Netor.Sayinput.Domain.Models;

/// <summary>热词三路的当前快照。屏幕提词未接入时可以为空，不伪造词条。</summary>
public sealed record HotwordSnapshot(
    IReadOnlyList<string> ScreenTerms,
    IReadOnlyList<string> StaticTerms,
    IReadOnlyList<string> HistoryTerms);
