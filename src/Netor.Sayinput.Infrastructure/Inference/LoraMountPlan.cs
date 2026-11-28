using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Config;

namespace Netor.Sayinput.Infrastructure.Inference;

/// <summary>按 multi、extract、reminder 的顺序挂载实际存在的 LoRA，并记住各自 id。</summary>
internal sealed class LoraMountPlan
{
    private LoraMountPlan(IReadOnlyList<string> files, int? polishId, int? extractId, int? reminderId)
    {
        Files = files;
        PolishId = polishId;
        ExtractId = extractId;
        ReminderId = reminderId;
    }

    public IReadOnlyList<string> Files { get; }

    public int? PolishId { get; }

    public int? ExtractId { get; }

    public int? ReminderId { get; }

    public static LoraMountPlan Create(PathResolver paths, PolishOptions polish)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(polish);
        var directory = ResolveDirectory(paths, polish.LoraDir);
        var mounted = new List<string>();
        var polishId = TryAdd(mounted, directory, polish.MultiLora);
        var extractId = TryAdd(mounted, directory, polish.ExtractLora);
        var reminderId = TryAdd(mounted, directory, polish.ReminderLora);
        return new LoraMountPlan(mounted, polishId, extractId, reminderId);
    }

    public IReadOnlyList<LoraScale> AllZero() => Scales(null);

    public IReadOnlyList<LoraScale> For(InferencePurpose purpose)
    {
        var id = purpose switch
        {
            InferencePurpose.Polish => PolishId,
            InferencePurpose.Extract => ExtractId,
            InferencePurpose.Reminder => ReminderId,
            _ => null,
        };
        if (id is null)
        {
            throw new AsrInferenceException("所需 LoRA 文件不存在，已拒绝这次文本推理。");
        }

        return Scales(id);
    }

    /// <summary>配置写的是目录名时，按 07 §5.1 落到 models 下；已经带目录则按安装目录解析。</summary>
    public static string ResolveDirectory(PathResolver paths, string loraDir)
    {
        if (string.IsNullOrWhiteSpace(loraDir))
        {
            loraDir = "polish_lora";
        }

        var trimmed = loraDir.Trim();
        if (trimmed.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || trimmed.Contains(Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(trimmed))
        {
            return paths.ResolveInstall(trimmed);
        }

        return paths.ResolveInstall(Path.Combine("models", trimmed));
    }

    private IReadOnlyList<LoraScale> Scales(int? activeId)
    {
        var scales = new LoraScale[Files.Count];
        for (var i = 0; i < scales.Length; i++)
        {
            scales[i] = new LoraScale(i, i == activeId ? 1 : 0);
        }

        return scales;
    }

    private static int? TryAdd(List<string> mounted, string directory, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var path = Path.Combine(directory, fileName.Trim());
        if (!File.Exists(path))
        {
            return null;
        }

        mounted.Add(path);
        return mounted.Count - 1;
    }
}

/// <summary>请求体里的一个 LoRA scale。转写必须把已挂载项全部写成 0。</summary>
internal readonly record struct LoraScale(int Id, double Scale);
