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

    /// <summary>
    /// 按当前引擎组合列出启动时要核对的资产。
    /// <para>
    /// 不能无条件要求全套本地资产：转写与整理都走线上时，本地 ASR 主模型、mmproj 与 LoRA
    /// 根本不参与计算，把它们列成必需项会让纯线上用户一启动就被「模型缺失」弹窗拦住，连预热都不发起。
    /// </para>
    /// <para>
    /// 反过来也不能按「引擎不在进程内」就裁掉：<see cref="AsrEngineKind.Http"/> 是本地 llama-server 子进程，
    /// 启动时照样要 <c>-m</c> 与 <c>--mmproj</c>；本地整理与 HTTP 整理都会挂本地 LoRA；
    /// 三种整理实现都从本地读人格提示词。裁剪边界必须贴着实际读文件的代码走，不能凭引擎名字猜。
    /// </para>
    /// <para>必读矩阵见<see cref="Create"/> 内的分步注释。</para>
    /// </summary>
    public static IReadOnlyList<ModelAssetCheck> Create(AppOptions options, ModelIntegrityManifest? manifest)
    {
        ArgumentNullException.ThrowIfNull(options);
        var polish = LoraRelativeDirectory(options.Polish.LoraDir);
        var multi = string.IsNullOrWhiteSpace(options.Polish.MultiLora) ? "multi-lora.gguf" : options.Polish.MultiLora;

        // 进程内转写与 HTTP 转写都要本地权重：InProcess 直接 LoadFromFile，
        // Http 拉起 llama-server 时传 -m 与 --mmproj。只有供应商子进程把音频送出去，不读这两份文件。
        var weightsByAsr = options.Asr.Engine is AsrEngineKind.InProcess or AsrEngineKind.Http;

        var localPolish = options.Polish.Engine == PolishEngineKind.Local;

        // 本地整理用的是与转写共用的那个宿主，而 LlamaInProcessHost.LoadCore 没有「只加载整理」的分支：
        // 它无条件读 ASR 主模型与 mmproj。所以即使转写走供应商，只要整理是本地，这两份权重照样必需。
        var needsWeights = weightsByAsr || localPolish;

        // LoRA 只有本地整理真正挂载：进程内宿主按 LoraMountPlan 逐个 LoadLoraFromFile，
        // HTTP 整理也靠 llama-server 的 --lora 读本地文件。线上整理不碰 LoRA。
        var needsLora = localPolish;

        // 提示词例外：三种整理实现都从 polish.loraDir 读人格 system，线上整理同样读本地文件
        // （OnlinePolishEngine.Prompts → PolishPromptCatalog.LoadAsync），因此与引擎无关，恒定必需。
        var assets = new List<ModelAssetCheck>();
        if (needsWeights)
        {
            assets.Add(Entry("asr", "ASR 模型", options.Asr.ModelPath, false, AsrMinBytes, manifest));
            assets.Add(Entry("mmproj", "音频投影", options.Asr.MmprojPath, false, MmprojMinBytes, manifest));
        }

        assets.Add(Entry("vad", "Silero VAD", "models/silero_vad.onnx", false, VadMinBytes, manifest));

        if (needsLora)
        {
            assets.Add(Entry("lora", "整理 LoRA", polish, true, 0, manifest));
            assets.Add(Entry("lora-multi", "整理 LoRA", Combine(polish, multi), false, LoraMinBytes, manifest));
        }

        assets.Add(Entry("prompt-basic", "保守整理提示词", Combine(polish, "basic_prompt.txt"), false, PromptMinBytes, manifest));
        assets.Add(Entry("prompt-deep", "深度整理提示词", Combine(polish, "deep_prompt.txt"), false, PromptMinBytes, manifest));
        assets.Add(Entry("prompt-mail", "邮件整理提示词", Combine(polish, "mail_prompt.txt"), false, PromptMinBytes, manifest));
        assets.Add(Entry("prompt-genz", "00后整理提示词", Combine(polish, "genz_prompt.txt"), false, PromptMinBytes, manifest));
        assets.Add(Entry("prompt-tech", "软件工程师提示词", Combine(polish, "tech_prompt.txt"), false, PromptMinBytes, manifest));
        assets.Add(Entry("prompt-spec", "技术方案提示词", Combine(polish, "spec_prompt.txt"), false, PromptMinBytes, manifest));
        assets.Add(Entry("prompt-review", "代码评审提示词", Combine(polish, "review_prompt.txt"), false, PromptMinBytes, manifest));

        return assets;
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
