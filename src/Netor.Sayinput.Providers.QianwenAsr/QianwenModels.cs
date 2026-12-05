namespace Netor.Sayinput.Providers.QianwenAsr;

/// <summary>
/// 千问实时识别模型的判定与候选值构建（05 §5.5 的 <c>choices</c> 契约）。
/// </summary>
/// <remarks>
/// 百炼没有暴露「按接口类型可用的模型」查询接口：同一份模型列表混着离线文件转写、录音文件识别、
/// 语音合成等模型，直接全量塞进下拉等于让用户踩坑。这里改为内置清单：
/// 只列确认走 Qwen-Audio-ASR-Message（run-task / finish-task）协议的模型，推荐项固定排第一。
/// 新增模型时只需扩展本清单，不影响主程序。
/// </remarks>
public static class QianwenModels
{
    /// <summary>文档给出的实时会话式识别稳定 ID；与 manifest 的 <c>model</c> 默认值一致。</summary>
    public const string Recommended = "qwen-audio-3.1-asr-flash-message";

    /// <summary>流式分片版本，交互节奏不同但协议一致，作为备选。</summary>
    public const string Streaming = "qwen-audio-3.1-asr-flash-streaming";

    /// <summary>内置候选：推荐项在前，其余保持文档顺序。</summary>
    private static readonly string[] Candidates =
    [
        Recommended,
        Streaming,
        "qwen3-asr-flash-realtime",
        "qwen3-asr-flash",
    ];

    /// <summary>
    /// 确认不走本接口的模型族前缀（fun-asr 走录音文件识别，paraformer / sensevoice 走另一套
    /// WebSocket 协议与路径）。只用于提前拦截，不做白名单。
    /// </summary>
    private static readonly string[] UnsupportedPrefixes =
    [
        "fun-asr",
        "paraformer",
        "sensevoice",
    ];

    /// <summary>是否属于已知不兼容本接口的模型族。</summary>
    public static bool IsKnownUnsupported(string model) =>
        !string.IsNullOrWhiteSpace(model)
        && UnsupportedPrefixes.Any(prefix => model.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>是否推荐模型。</summary>
    public static bool IsRecommended(string model) =>
        string.Equals(model, Recommended, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 生成内置候选清单。用户当前配置的模型不在清单里时补到第二位，
    /// 避免下拉一打开就把用户正在用的值冲掉。
    /// </summary>
    public static ModelChoice[] BuildChoices(string? currentModel = null)
    {
        var ordered = new List<string>(Candidates);

        if (!string.IsNullOrWhiteSpace(currentModel)
            && !ordered.Contains(currentModel, StringComparer.OrdinalIgnoreCase))
        {
            ordered.Insert(1, currentModel);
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

        return IsKnownUnsupported(id) ? id + "（不支持本接口）" : id;
    }
}

/// <summary>一个模型候选。设置页把它当 <c>constraints.options</c> 的等价物。</summary>
public sealed record ModelChoice
{
    [System.Text.Json.Serialization.JsonPropertyName("value")]
    public required string Value { get; init; }

    [System.Text.Json.Serialization.JsonPropertyName("label")]
    public required string Label { get; init; }
}
