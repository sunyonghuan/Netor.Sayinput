using System.Text.Json;

namespace Netor.Sayinput.Providers.QwenRealtime;

/// <summary>
/// 千问 realtime 目录类 CLI 命令（执行 07 §3 Qwen 节）：models / voices / voice-validate。
/// 全部基于 <see cref="QwenCatalog"/> 静态目录，不联网；
/// 结果经 <see cref="CliSupport.WriteResultAsync"/> 写单行 JSON，message/data 不含 apiKey。
/// 退出码：0 成功；2 参数错（配置不可用 / 缺 --voice-id）；5 音色无效。
/// </summary>
internal static class CatalogCommands
{
    /// <summary>配置不可用时的统一文案（脱敏：不回显路径与凭据）。</summary>
    private const string ConfigInvalidMessage = "配置文件不存在或格式非法";

    /// <summary>
    /// models 命令：输出官方 realtime 模型静态目录（不联网）。
    /// 当前 config.model 非空且不在清单（忽略大小写）时补到第二位（value=label=原值）。
    /// 配置不可用退 2；成功退 0，data 含 source="static"、catalogDate 与 choices。
    /// </summary>
    /// <param name="args">原始命令行参数（读取 --config）。</param>
    /// <param name="stdout">进程原始 stdout 流。</param>
    /// <returns>退出码：0 成功；2 配置不可用。</returns>
    public static async Task<int> ModelsAsync(string[] args, Stream stdout)
    {
        var config = CliSupport.LoadCliConfig(CliSupport.ReadArg(args, "--config"));
        if (config is null)
        {
            await CliSupport.WriteResultAsync(stdout, false, ConfigInvalidMessage, null).ConfigureAwait(false);
            return 2;
        }

        var choices = new List<(string Value, string Label)>(QwenCatalog.Models);
        var model = config.Model;
        if (!string.IsNullOrWhiteSpace(model) && !ContainsModel(choices, model))
        {
            choices.Insert(1, (model, model));
        }

        await CliSupport.WriteResultAsync(
            stdout,
            true,
            $"已载入 {choices.Count} 个官方 realtime 模型（静态目录）",
            json => WriteCatalogData(json, choices)).ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// voices 命令：按 config.model 选择音色静态目录（不联网）。
    /// model 缺失或不以 "qwen-audio-3." 开头时默认 3.1 目录并在 message 说明。
    /// 配置不可用退 2；成功退 0，data 含 source="static"、catalogDate 与 choices。
    /// </summary>
    /// <param name="args">原始命令行参数（读取 --config）。</param>
    /// <param name="stdout">进程原始 stdout 流。</param>
    /// <returns>退出码：0 成功；2 配置不可用。</returns>
    public static async Task<int> VoicesAsync(string[] args, Stream stdout)
    {
        var config = CliSupport.LoadCliConfig(CliSupport.ReadArg(args, "--config"));
        if (config is null)
        {
            await CliSupport.WriteResultAsync(stdout, false, ConfigInvalidMessage, null).ConfigureAwait(false);
            return 2;
        }

        var model = config.Model;
        var choices = QwenCatalog.GetVoices(model);
        var message = $"已载入 {choices.Length} 个音色（静态目录）";
        if (model is null || !model.StartsWith("qwen-audio-3.", StringComparison.OrdinalIgnoreCase))
        {
            message += "；未识别模型，默认按 3.1 系列目录";
        }

        await CliSupport.WriteResultAsync(
            stdout, true, message,
            json => WriteCatalogData(json, choices)).ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// voice-validate 命令：离线校验音色 ID。--voice-id 优先，空白回退 config.voiceId，皆空退 2。
    /// 命中当前模型目录退 0（method="catalog"）；未命中但形如 {model}- 前缀的复刻音色
    /// 退 0（method="pattern"，无法离线校验）；其余退 5（reason="not_found"）。
    /// </summary>
    /// <param name="args">原始命令行参数（读取 --config 与 --voice-id）。</param>
    /// <param name="stdout">进程原始 stdout 流。</param>
    /// <returns>退出码：0 命中或复刻前缀；2 参数错；5 音色无效。</returns>
    public static async Task<int> VoiceValidateAsync(string[] args, Stream stdout)
    {
        var config = CliSupport.LoadCliConfig(CliSupport.ReadArg(args, "--config"));
        if (config is null)
        {
            await CliSupport.WriteResultAsync(stdout, false, ConfigInvalidMessage, null).ConfigureAwait(false);
            return 2;
        }

        var voiceId = CliSupport.ReadArg(args, "--voice-id");
        if (string.IsNullOrWhiteSpace(voiceId))
        {
            voiceId = config.VoiceId;
        }

        if (string.IsNullOrWhiteSpace(voiceId))
        {
            await CliSupport.WriteResultAsync(stdout, false, "缺少 --voice-id 参数", null).ConfigureAwait(false);
            return 2;
        }

        if (QwenCatalog.ContainsVoice(config.Model, voiceId))
        {
            await CliSupport.WriteResultAsync(
                stdout, true, "音色 ID 已命中当前模型的静态目录",
                json => WriteVoiceData(json, voiceId, "method", "catalog")).ConfigureAwait(false);
            return 0;
        }

        var model = config.Model;
        if (!string.IsNullOrWhiteSpace(model)
            && voiceId.StartsWith(model + "-", StringComparison.OrdinalIgnoreCase))
        {
            await CliSupport.WriteResultAsync(
                stdout, true, "复刻音色无法离线校验，以实际会话为准",
                json => WriteVoiceData(json, voiceId, "method", "pattern")).ConfigureAwait(false);
            return 0;
        }

        await CliSupport.WriteResultAsync(
            stdout, false, "音色 ID 不在当前模型的可用列表中，请重新拉取或核对官方文档",
            json => WriteVoiceData(json, voiceId, "reason", "not_found")).ConfigureAwait(false);
        return 5;
    }

    /// <summary>判断模型 ID 是否已在目录中（按 Value 忽略大小写精确匹配）。</summary>
    private static bool ContainsModel(List<(string Value, string Label)> choices, string model)
    {
        foreach (var (value, _) in choices)
        {
            if (string.Equals(value, model, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>写出目录类 data 对象：source="static"、catalogDate 与 choices（每项 {value,label}）。</summary>
    private static void WriteCatalogData(Utf8JsonWriter json, IReadOnlyList<(string Value, string Label)> choices)
    {
        json.WriteStartObject();
        json.WriteString("source", "static");
        json.WriteString("catalogDate", QwenCatalog.CatalogDate);
        json.WriteStartArray("choices");
        foreach (var (value, label) in choices)
        {
            json.WriteStartObject();
            json.WriteString("value", value);
            json.WriteString("label", label);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        json.WriteEndObject();
    }

    /// <summary>写出 voice-validate 的 data 对象：voiceId 加一个判定字段（method 或 reason）。</summary>
    private static void WriteVoiceData(Utf8JsonWriter json, string voiceId, string fieldName, string fieldValue)
    {
        json.WriteStartObject();
        json.WriteString("voiceId", voiceId);
        json.WriteString(fieldName, fieldValue);
        json.WriteEndObject();
    }
}