using System.Text.Json;

namespace Netor.Sayinput.Providers.MossLiveRealtime;

/// <summary>
/// MOSS 动态目录类 CLI 命令（执行 07 §3 MOSS 节）：models / voices / voice-validate。
/// 全部基于 <see cref="MossCatalog"/> 动态 API 拉取（Bearer，15s，voices 翻页上限 4 页、512 项截断）；
/// 结果经 <see cref="CliSupport.WriteResultAsync"/> 写单行 JSON，message/data 不含 apiKey。
/// 退出码：0 成功；2 参数错（配置不可用 / 缺 --voice-id）；3 协议错；4 连接失败；5 音色无效。
/// </summary>
internal static class CatalogCommands
{
    /// <summary>配置不可用时的统一文案（脱敏：不回显路径与凭据）。</summary>
    private const string ConfigInvalidMessage = "配置文件不存在或格式非法";

    /// <summary>
    /// models 命令：经 GET /v1/models 拉取账号模型列表（推荐 moss-live-1.0 补首位，
    /// moss-vl-realtime- 前缀排末尾标注，排序逻辑在 <see cref="MossCatalog.FetchModelsAsync"/>）。
    /// 配置不可用退 2；拉取失败按 <see cref="CatalogResult.ExitCode"/> 退 3/4；
    /// 成功退 0，data 含 source="api" 与 choices，message 透传拉取结果文案。
    /// </summary>
    /// <param name="args">原始命令行参数（读取 --config）。</param>
    /// <param name="stdout">进程原始 stdout 流。</param>
    /// <returns>退出码：0 成功；2 配置不可用；3 协议错；4 连接失败。</returns>
    public static async Task<int> ModelsAsync(string[] args, Stream stdout)
    {
        var config = CliSupport.LoadCliConfig(CliSupport.ReadArg(args, "--config"));
        if (config is null)
        {
            await CliSupport.WriteResultAsync(stdout, false, ConfigInvalidMessage, null).ConfigureAwait(false);
            return 2;
        }

        var result = await MossCatalog.FetchModelsAsync(config).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            await CliSupport.WriteResultAsync(stdout, false, result.Message, null).ConfigureAwait(false);
            return result.ExitCode;
        }

        await CliSupport.WriteResultAsync(
            stdout, true, result.Message,
            json => WriteCatalogData(json, result.Choices ?? [])).ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// voices 命令：经 GET /v1/audio/voices 拉取账号级音色目录（含复刻音色，翻页合并；
    /// 超 512 项截断的说明由 <see cref="MossCatalog.FetchVoicesAsync"/> 写入 message）。
    /// 配置不可用退 2；拉取失败按 <see cref="CatalogResult.ExitCode"/> 退 3/4；
    /// 成功退 0，data 含 source="api" 与 choices。
    /// </summary>
    /// <param name="args">原始命令行参数（读取 --config）。</param>
    /// <param name="stdout">进程原始 stdout 流。</param>
    /// <returns>退出码：0 成功；2 配置不可用；3 协议错；4 连接失败。</returns>
    public static async Task<int> VoicesAsync(string[] args, Stream stdout)
    {
        var config = CliSupport.LoadCliConfig(CliSupport.ReadArg(args, "--config"));
        if (config is null)
        {
            await CliSupport.WriteResultAsync(stdout, false, ConfigInvalidMessage, null).ConfigureAwait(false);
            return 2;
        }

        var result = await MossCatalog.FetchVoicesAsync(config).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            await CliSupport.WriteResultAsync(stdout, false, result.Message, null).ConfigureAwait(false);
            return result.ExitCode;
        }

        await CliSupport.WriteResultAsync(
            stdout, true, result.Message,
            json => WriteCatalogData(json, result.Choices ?? [])).ConfigureAwait(false);
        return 0;
    }

    /// <summary>
    /// voice-validate 命令：在线校验音色 ID。--voice-id 优先，空白回退 config.voiceId，皆空退 2。
    /// 拉取账号音色目录（同 voices 翻页）后按 Value 忽略大小写精确匹配：
    /// 命中退 0（method="api"，仅证明账号可用，模型上下文以实际会话为准）；
    /// 未命中退 5（reason="not_found"，目录可能截断，message 提示以实际会话为准）。
    /// 拉取失败退 3/4，不降级静态目录（MOSS 无官方静态目录，07 定稿 §3）。
    /// </summary>
    /// <param name="args">原始命令行参数（读取 --config 与 --voice-id）。</param>
    /// <param name="stdout">进程原始 stdout 流。</param>
    /// <returns>退出码：0 命中；2 参数错；3 协议错；4 连接失败；5 音色无效。</returns>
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

        var result = await MossCatalog.FetchVoicesAsync(config).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            await CliSupport.WriteResultAsync(stdout, false, result.Message, null).ConfigureAwait(false);
            return result.ExitCode;
        }

        if (ContainsVoice(result.Choices ?? [], voiceId))
        {
            await CliSupport.WriteResultAsync(
                stdout, true, "已确认账号可用；模型上下文以实际会话为准",
                json => WriteVoiceData(json, voiceId, "method", "api")).ConfigureAwait(false);
            return 0;
        }

        await CliSupport.WriteResultAsync(
            stdout, false, "音色 ID 不在账号可用列表中，请重新拉取或核对；若目录已截断请以实际会话为准",
            json => WriteVoiceData(json, voiceId, "reason", "not_found")).ConfigureAwait(false);
        return 5;
    }

    /// <summary>判断音色 ID 是否已在目录中（按 Value 忽略大小写精确匹配）。</summary>
    private static bool ContainsVoice(IReadOnlyList<(string Value, string Label)> choices, string voiceId)
    {
        foreach (var (value, _) in choices)
        {
            if (string.Equals(value, voiceId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 在 data 对象内写目录类属性：source="api" 与 choices（每项 {value,label}）。
    /// 注意 MOSS 版 <see cref="CliSupport.WriteResultAsync"/> 已开好 data 对象，回调只写属性。
    /// </summary>
    private static void WriteCatalogData(Utf8JsonWriter json, IReadOnlyList<(string Value, string Label)> choices)
    {
        json.WriteString("source", "api");
        json.WriteStartArray("choices");
        foreach (var (value, label) in choices)
        {
            json.WriteStartObject();
            json.WriteString("value", value);
            json.WriteString("label", label);
            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    /// <summary>在 data 对象内写 voice-validate 属性：voiceId 加一个判定字段（method 或 reason）。</summary>
    private static void WriteVoiceData(Utf8JsonWriter json, string voiceId, string fieldName, string fieldValue)
    {
        json.WriteString("voiceId", voiceId);
        json.WriteString(fieldName, fieldValue);
    }
}