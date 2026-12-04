namespace Netor.Sayinput.Providers.Mosslive;

/// <summary>
/// 实时对话模型的判定与候选值构建（05 §5.5 的 <c>choices</c> 契约）。
/// </summary>
/// <remarks>
/// 不能用「白名单前缀」判定：<c>GET /v1/models</c> 返回的列表里<b>没有</b> <c>moss-live-1.0</c>，
/// 而它恰恰是文档给出的实时对话稳定 ID，实测能正常转写。反过来，列表里的
/// <c>moss-vl-realtime-1.0</c> 连上 <c>/v1/realtime</c> 后报 <c>protocol_version = vl-api-v2</c>，
/// 随后以 1002 <c>invalid control event</c> 断开。
/// 所以只能「排除已知不兼容的模型族」，其余放行——将来新增的实时模型前缀未知，白名单会误杀。
/// </remarks>
public static class RealtimeModels
{
    /// <summary>文档给出的实时对话稳定 ID；也与 manifest 的 <c>model</c> 默认值一致。</summary>
    public const string Recommended = "moss-live-1.0";

    /// <summary>文档给出的实时对话快照 ID，用于复现固定版本结果。</summary>
    public const string RecommendedSnapshot = "moss-live-1.0-2026-11-02";

    /// <summary>
    /// 已知不接受 <c>attach_session</c>/<c>mic_state</c> 的模型族前缀（实测确认）。
    /// <c>moss-vl-realtime-*</c> 走 <c>vl-api-v2</c> 协议，与实时语音控制事件不兼容。
    /// </summary>
    private static readonly string[] UnsupportedPrefixes = ["moss-vl-realtime-"];

    /// <summary>是否属于已知不兼容的模型族。</summary>
    public static bool IsKnownUnsupported(string model) =>
        !string.IsNullOrWhiteSpace(model)
        && UnsupportedPrefixes.Any(prefix => model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>是否推荐模型（稳定 ID 或快照 ID）。</summary>
    public static bool IsRecommended(string model) =>
        string.Equals(model, Recommended, StringComparison.OrdinalIgnoreCase)
        || string.Equals(model, RecommendedSnapshot, StringComparison.OrdinalIgnoreCase);

    /// <summary>按「推荐 → 未知 → 已知不兼容」排序，让下拉默认落在能用的模型上。</summary>
    public static int Rank(string model) =>
        IsRecommended(model) ? 0 : IsKnownUnsupported(model) ? 2 : 1;

    /// <summary>
    /// 生成模型候选：推荐模型永远排第一（即便接口没返回），已知不兼容的排到最后并加标注，
    /// 其余保持服务端顺序。设置页按返回顺序渲染，用户第一眼就能选到能用的那个。
    /// </summary>
    public static ModelChoice[] BuildChoices(IReadOnlyList<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);

        var ordered = ids
            .OrderBy(Rank)
            .ThenBy(id => id, StringComparer.Ordinal)
            .ToList();

        // 接口列表里没有推荐模型时补上：它是实时对话稳定 ID，不补用户就没有正确选项。
        if (!ordered.Contains(Recommended, StringComparer.OrdinalIgnoreCase))
        {
            ordered.Insert(0, Recommended);
        }

        return ordered
            .Select(id => new ModelChoice { Value = id, Label = Label(id) })
            .ToArray();
    }

    private static string Label(string id)
    {
        if (IsRecommended(id))
        {
            return id + "（推荐，实时转写）";
        }

        return IsKnownUnsupported(id) ? id + "（不支持实时转写）" : id;
    }
}
