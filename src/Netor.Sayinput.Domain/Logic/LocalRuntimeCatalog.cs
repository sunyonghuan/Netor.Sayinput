using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Logic;


/// <summary>
/// 本地推理运行时的存在性判断（07 §2.2.1、发布分卷）。
/// <para>
/// 线上版发行包不带 <c>runtimes/</c>，此时任何走到进程内推理的路径都会拿到底层
/// 动态库加载失败 —— 原生错误信息只会说「找不到 llama.dll」，用户看不出这是
/// 「装错了包」还是「装坏了」。这里把判定提前，给出可执行的提示。
/// </para>
/// <para>
/// 只判断目录与文件名，不加载任何动态库：Native AOT 下探测性加载可能留在进程里，
/// 而动态库一旦加载就不能再换后端。
/// </para>
/// </summary>
public static class LocalRuntimeCatalog
{
    /// <summary>LLamaSharp 原生库所在目录名（相对安装目录）。</summary>
    public const string RuntimeDirectory = "runtimes";

    /// <summary>各平台推理核心库的候选文件名。</summary>
    private static readonly string[] CoreLibraryNames =
    [
        "llama.dll",
        "libllama.so",
        "libllama.dylib",
    ];

    /// <summary>
    /// 判断安装目录里是否带本地推理运行时。
    /// </summary>
    /// <param name="installDirectory">安装目录（<c>AppContext.BaseDirectory</c>）。</param>
    /// <param name="rid">目标 RID，例如 <c>win-x64</c>；空串表示按当前进程推断。</param>
    public static bool HasLocalInference(string installDirectory, string? rid = null)
    {
        ArgumentNullException.ThrowIfNull(installDirectory);

        var runtimes = Path.Combine(Path.GetFullPath(installDirectory), RuntimeDirectory);
        if (!Directory.Exists(runtimes))
        {
            return false;
        }

        var target = string.IsNullOrWhiteSpace(rid) ? CurrentRid() : rid.Trim();
        var native = Path.Combine(runtimes, target, "native");
        if (!Directory.Exists(native))
        {
            return false;
        }

        // Windows 与 Linux 把不同指令集/显卡后端放在 native 下的子目录，macOS 是平铺。
        // 两条路径都查，任一命中即视为齐全；具体能否用由 DryRun 决定。
        foreach (var name in CoreLibraryNames)
        {
            if (File.Exists(Path.Combine(native, name)))
            {
                return true;
            }

            foreach (var sub in Directory.EnumerateDirectories(native))
            {
                if (File.Exists(Path.Combine(sub, name)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// 缺本地推理运行时时的统一提示语。写清「这台安装是哪个版本」和「三条出路」，
    /// 避免用户误以为程序坏了。
    /// </summary>
    /// <param name="edition">
    /// 发行版标识，见 <see cref="EditionNames"/>；传 <see langword="null"/> 表示调用方不知道，
    /// 只说「本次安装」。真正报错时两种情形文字都成立：线上版本来就不带此目录，
    /// 本地版可能是被解压工具略过了空目录或用户手动删过。
    /// </param>
    public static string MissingRuntimeMessage(string? edition = null)
    {
        var head = edition is null
            ? "本次安装不含本地推理运行时"
            : $"本次安装是{EditionNames.Display(edition)}，不含本地推理运行时";
        return head + "，无法在进程内加载模型。"
            + "请改用语音供应商或线上整理（设置页可切换），或换用带本地推理的完整包。";
    }

    /// <summary>按当前进程推断 RID，只覆盖首版支持的五个目标。</summary>

    /// <summary>按当前进程推断 RID，只覆盖首版支持的五个目标。</summary>
    public static string CurrentRid()
    {
        var arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture;
        var arm = arch == System.Runtime.InteropServices.Architecture.Arm64;
        if (OperatingSystem.IsWindows())
        {
            return "win-x64";
        }

        if (OperatingSystem.IsMacOS())
        {
            return arm ? "osx-arm64" : "osx-x64";
        }

        return arm ? "linux-arm64" : "linux-x64";
    }
}
