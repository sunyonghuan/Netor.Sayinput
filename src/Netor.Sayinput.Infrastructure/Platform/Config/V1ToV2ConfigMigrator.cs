using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Netor.Sayinput.Infrastructure.Platform.Config;

/// <summary>把 Python 版（v1）配置迁移到 C# 版（v2），对应 07 §2.4 的 v1→v2 映射表。</summary>
public sealed class V1ToV2ConfigMigrator : IConfigMigrator
{
    private static readonly HashSet<string> KnownKeys = new(StringComparer.Ordinal)
    {
        "input_mode",
        "ptt_keep_model",
        "ptt_idle_unload_seconds",
        "device",
        "polish_mode",
        "gguf_model",
        "llama_port",
        "panel_max_h",
    };

    public int FromVersion => 1;

    public int ToVersion => 2;

    public JsonObject Migrate(JsonObject source, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(logger);

        var result = new JsonObject();
        var legacy = new JsonObject();

        foreach (var (key, value) in source)
        {
            if (!KnownKeys.Contains(key))
            {
                // 未知键保留在 legacy 对象中，不丢弃（07 §2.4）。
                legacy[key] = value?.DeepClone();
            }
        }

        // input_mode -> inputMode（枚举名转换）
        if (source.TryGetPropertyValue("input_mode", out var inputModeNode) && inputModeNode is not null)
        {
            result["inputMode"] = MapInputMode(inputModeNode.GetValue<string>());
        }

        // ptt_keep_model / ptt_idle_unload_seconds -> ptt.*（拍平转嵌套）
        var ptt = EnsureObject(result, "ptt");
        if (source.TryGetPropertyValue("ptt_keep_model", out var keepModelNode) && keepModelNode is not null)
        {
            ptt["keepModel"] = keepModelNode.DeepClone();
        }

        if (source.TryGetPropertyValue("ptt_idle_unload_seconds", out var idleNode) && idleNode is not null)
        {
            ptt["idleUnloadSeconds"] = idleNode.DeepClone();
        }

        // device -> asr.backend（旧值可能失真，统一改为 Auto 并重新探测）
        var asr = EnsureObject(result, "asr");
        if (source.ContainsKey("device"))
        {
            asr["backend"] = "Auto";
            logger.LogInformation("旧配置 device 迁移为 asr.backend=Auto，将重新探测计算后端");
        }

        // polish_mode -> polish.mode（中文枚举转英文）
        var polish = EnsureObject(result, "polish");
        if (source.TryGetPropertyValue("polish_mode", out var polishModeNode) && polishModeNode is not null)
        {
            polish["mode"] = MapPolishMode(polishModeNode.GetValue<string>());
        }

        // gguf_model -> asr.modelPath
        if (source.TryGetPropertyValue("gguf_model", out var ggufNode) && ggufNode is not null)
        {
            asr["modelPath"] = ggufNode.DeepClone();
        }

        // llama_port -> asr.httpPort
        if (source.TryGetPropertyValue("llama_port", out var portNode) && portNode is not null)
        {
            asr["httpPort"] = portNode.DeepClone();
        }

        // panel_max_h -> ui.panelMaxHeight
        if (source.TryGetPropertyValue("panel_max_h", out var panelNode) && panelNode is not null)
        {
            EnsureObject(result, "ui")["panelMaxHeight"] = panelNode.DeepClone();
        }

        result["schemaVersion"] = 2;

        if (legacy.Count > 0)
        {
            result["legacy"] = legacy;
        }

        return result;
    }

    private static JsonObject EnsureObject(JsonObject root, string key)
    {
        if (root.TryGetPropertyValue(key, out var node) && node is JsonObject existing)
        {
            return existing;
        }

        var created = new JsonObject();
        root[key] = created;
        return created;
    }

    private static string MapInputMode(string? raw) => raw switch
    {
        "voice_wake" or "wake" or "VoiceWake" => "VoiceWake",
        _ => "PushToTalk",
    };

    private static string MapPolishMode(string? raw) => raw switch
    {
        "深度整理" or "deep" or "Deep" => "Deep",
        "邮件整理" or "mail" or "Mail" => "Mail",
        "00后整理" or "genz" or "GenZ" => "GenZ",
        "技术整理" or "技术" or "tech" or "Tech" or "软件工程师" => "Tech",
        "方案整理" or "方案" or "spec" or "Spec" or "技术方案" => "Spec",
        "评审整理" or "评审" or "review" or "Review" or "代码评审" => "Review",
        _ => "Light",
    };
}
