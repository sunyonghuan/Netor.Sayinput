namespace Netor.Sayinput.Domain.Models;

/// <summary>热词三路的当前快照。屏幕词只来自内存缓存，读不到界面时为空。</summary>
public sealed record HotwordSnapshot(
    IReadOnlyList<string> ScreenTerms,
    IReadOnlyList<string> StaticTerms,
    IReadOnlyList<string> HistoryTerms);
