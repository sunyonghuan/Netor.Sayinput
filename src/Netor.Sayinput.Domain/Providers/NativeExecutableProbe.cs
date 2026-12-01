namespace Netor.Sayinput.Domain.Providers;

/// <summary>
/// 入口文件是否为原生单文件（05 §8 规则 14、02 §9 D8）。
/// 判定只看文件头魔数，不启动进程：Native AOT 产物是原生可执行体，
/// 托管依赖产物会带 <c>MZ</c> 头但同目录存在 <c>*.dll</c> / <c>*.deps.json</c> / <c>hostfxr*</c>。
/// </summary>
public static class NativeExecutableProbe
{
    /// <summary>禁止出现的托管运行时伴随文件模式（同目录）。</summary>
    private static readonly string[] ManagedSidecarPatterns =
    [
        "*.dll",
        "*.deps.json",
        "*.runtimeconfig.json",
        "hostfxr*",
        "libhostfxr*",
        "coreclr*",
        "libcoreclr*",
    ];

    /// <summary>检查入口可执行体。返回 false 时给出原因。</summary>
    public static bool LooksLikeNativeSingleFile(string entryPath, out string? reason)
    {
        reason = null;

        if (!File.Exists(entryPath))
        {
            reason = "入口文件不存在";
            return false;
        }

        var directory = Path.GetDirectoryName(entryPath);
        if (directory is not null)
        {
            foreach (var pattern in ManagedSidecarPatterns)
            {
                var hit = Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly).Any();
                if (hit)
                {
                    reason = $"入口同目录存在托管运行时文件（{pattern}）";
                    return false;
                }
            }
        }

        if (!HasNativeHeader(entryPath, out var headerReason))
        {
            reason = headerReason;
            return false;
        }

        return true;
    }

    /// <summary>按平台判定文件头：Windows 要求 <c>MZ</c>；ELF 要求 <c>\x7fELF</c>；Mach-O 校验魔数。</summary>
    private static bool HasNativeHeader(string path, out string? reason)
    {
        reason = null;

        Span<byte> head = stackalloc byte[4];
        int read;

        try
        {
            using var stream = File.OpenRead(path);
            read = stream.Read(head);
        }
        catch (IOException ex)
        {
            reason = $"入口无法读取：{ex.Message}";
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            reason = $"入口无权读取：{ex.Message}";
            return false;
        }

        if (read < 4)
        {
            reason = "入口文件过短，不是可执行体";
            return false;
        }

        var isMz = head[0] == 0x4D && head[1] == 0x5A;
        var isElf = head[0] == 0x7F && head[1] == 0x45 && head[2] == 0x4C && head[3] == 0x46;

        // Mach-O 64 位：0xFEEDFACF（大端）或 0xCFFAEDFE（小端）；Universal 0xCAFEBABE。
        var isMachO = (head[0] == 0xCF && head[1] == 0xFA && head[2] == 0xED && head[3] == 0xFE)
            || (head[0] == 0xFE && head[1] == 0xED && head[2] == 0xFA && head[3] == 0xCF)
            || (head[0] == 0xCA && head[1] == 0xFE && head[2] == 0xBA && head[3] == 0xBE);

        if (isMz || isElf || isMachO)
        {
            return true;
        }

        reason = "入口文件头不是已知原生可执行格式";
        return false;
    }
}
