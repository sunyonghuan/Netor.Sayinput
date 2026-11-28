using Netor.Sayinput.Domain.Events;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Desktop.Shell;

/// <summary>启动时只检查关键文件是否存在，不加载模型。</summary>
public static class RuntimeProbe
{
    public static PipelineEvent Check(AppOptions options, string installDirectory)
    {
        ArgumentNullException.ThrowIfNull(options);
        var missing = new List<MissingAsset>();
        RequireFile(missing, "asr", "ASR 模型", options.Asr.ModelPath, installDirectory);
        RequireFile(missing, "mmproj", "音频投影", options.Asr.MmprojPath, installDirectory);
        RequireFile(missing, "vad", "Silero VAD", Path.Combine("models", "silero_vad.onnx"), installDirectory);
        var lora = Resolve(options.Polish.LoraDir, installDirectory);
        if (!Directory.Exists(lora))
        {
            missing.Add(new MissingAsset("lora", "整理 LoRA", "目录不存在"));
        }

        return missing.Count == 0
            ? new RuntimeCheckPassedEvent()
            : new RuntimeCheckFailedEvent(missing);
    }

    private static void RequireFile(List<MissingAsset> missing, string key, string label, string path, string installDirectory)
    {
        if (!File.Exists(Resolve(path, installDirectory)))
        {
            missing.Add(new MissingAsset(key, label, "文件不存在"));
        }
    }

    private static string Resolve(string path, string installDirectory)
    {
        var expanded = Environment.ExpandEnvironmentVariables(path);
        return Path.IsPathRooted(expanded)
            ? Path.GetFullPath(expanded)
            : Path.GetFullPath(Path.Combine(installDirectory, expanded));
    }
}
