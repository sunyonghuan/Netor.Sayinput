using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Logic;

/// <summary>
/// 启动必须看见的模型。大小下限来自 06 §7.1，只用来拦住空文件和截断文件。
/// 清单写了精确字节或 SHA256 时改由清单说了算。
/// </summary>
public static class ModelAssetCatalog
{
    public const long AsrMinBytes = 1_100_000_000;

    public const long MmprojMinBytes = 300_000_000;

    public const long VadMinBytes = 1_000_000;

    public const long LoraMinBytes = 20_000_000;

    public const long PromptMinBytes = 1;

    public static IReadOnlyList<ModelAssetCheck> Create(AppOptions options, ModelIntegrityManifest? manifest)
    {
        ArgumentNullException.ThrowIfNull(options);
        var polish = LoraRelativeDirectory(options.Polish.LoraDir);
        var multi = string.IsNullOrWhiteSpace(options.Polish.MultiLora) ? "multi-lora.gguf" : options.Polish.MultiLora;
        return
        [
            Entry("asr", "ASR 模型", options.Asr.ModelPath, false, AsrMinBytes, manifest),
            Entry("mmproj", "音频投影", options.Asr.MmprojPath, false, MmprojMinBytes, manifest),
            Entry("vad", "Silero VAD", "models/silero_vad.onnx", false, VadMinBytes, manifest),
            Entry("lora", "整理 LoRA", polish, true, 0, manifest),
            Entry("lora-multi", "整理 LoRA", Combine(polish, multi), false, LoraMinBytes, manifest),
            Entry("prompt-basic", "保守整理提示词", Combine(polish, "basic_prompt.txt"), false, PromptMinBytes, manifest),
            Entry("prompt-deep", "深度整理提示词", Combine(polish, "deep_prompt.txt"), false, PromptMinBytes, manifest),
            Entry("prompt-mail", "邮件整理提示词", Combine(polish, "mail_prompt.txt"), false, PromptMinBytes, manifest),
            Entry("prompt-genz", "00后整理提示词", Combine(polish, "genz_prompt.txt"), false, PromptMinBytes, manifest),
            Entry("prompt-tech", "软件工程师提示词", Combine(polish, "tech_prompt.txt"), false, PromptMinBytes, manifest),
            Entry("prompt-spec", "技术方案提示词", Combine(polish, "spec_prompt.txt"), false, PromptMinBytes, manifest),
            Entry("prompt-review", "代码评审提示词", Combine(polish, "review_prompt.txt"), false, PromptMinBytes, manifest),
        ];
    }

    /// <summary>
    /// 只写目录名时落到 models 下，与 LoraMountPlan、07 §5.1 一致。
    /// 已经带分隔符或绝对路径时不再加 models 前缀。
    /// </summary>
    public static string LoraRelativeDirectory(string? loraDir)
    {
        if (string.IsNullOrWhiteSpace(loraDir))
        {
            loraDir = "polish_lora";
        }

        var trimmed = loraDir.Trim();
        if (Path.IsPathRooted(trimmed))
        {
            return trimmed.Replace('\\', '/');
        }

        var normalized = trimmed.Replace('\\', '/').Trim('/');
        if (normalized.Contains('/', StringComparison.Ordinal))
        {
            return normalized;
        }

        return "models/" + normalized;
    }

    private static ModelAssetCheck Entry(
        string key,
        string label,
        string path,
        bool isDirectory,
        long minBytes,
        ModelIntegrityManifest? manifest)
    {
        var relative = Normalize(path);
        var listed = Find(manifest, relative);
        long? exact = listed is { Bytes: > 0 } ? listed.Bytes : null;
        var sha = isDirectory || string.IsNullOrWhiteSpace(listed?.Sha256) ? null : listed.Sha256.Trim();
        return new ModelAssetCheck(key, label, relative, isDirectory, minBytes, exact, sha);
    }

    private static ModelIntegrityEntry? Find(ModelIntegrityManifest? manifest, string relative)
    {
        if (manifest?.Files is null)
        {
            return null;
        }

        foreach (var file in manifest.Files)
        {
            if (file is not null
                && string.Equals(Normalize(file.Path), relative, StringComparison.OrdinalIgnoreCase))
            {
                return file;
            }
        }

        return null;
    }

    private static string Combine(string directory, string name) =>
        directory.TrimEnd('/') + "/" + name.Replace('\\', '/').TrimStart('/');

    private static string Normalize(string path)
    {
        var trimmed = path.Trim();
        var value = trimmed.Replace('\\', '/');
        return Path.IsPathRooted(trimmed) ? value : value.TrimStart('/');
    }
}
