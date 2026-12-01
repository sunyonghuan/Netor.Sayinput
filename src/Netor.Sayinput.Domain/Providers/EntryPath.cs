namespace Netor.Sayinput.Domain.Providers;

/// <summary>
/// 入口路径解析与越界判定（05 §8 规则 6）。拒绝 <c>..</c>、绝对路径、大小写差异逃逸与符号链接逃逸。
/// </summary>
public static class EntryPath
{
    /// <summary>
    /// 校验 <paramref name="entry"/> 并解析为绝对路径。
    /// 首段必须等于 <paramref name="rid"/>，解析后必须仍在 <c>speechs/&lt;id&gt;/&lt;rid&gt;/</c> 之内。
    /// </summary>
    public static bool TryResolve(
        string providerDirectory,
        string rid,
        string entry,
        out string? fullPath,
        out string? reason)
    {
        fullPath = null;
        reason = null;

        if (string.IsNullOrWhiteSpace(entry))
        {
            reason = "entry 为空";
            return false;
        }

        var normalized = entry.Replace('\\', '/').Trim();

        if (normalized.StartsWith('/') || Path.IsPathRooted(entry))
        {
            reason = "entry 不得为绝对路径";
            return false;
        }

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (segments.Any(s => s is ".." or "."))
        {
            reason = "entry 不得含 .. 或 .";
            return false;
        }

        if (segments.Length != 2)
        {
            // 05 §3.2：entry 形如 <rid>/provider(.exe)，只允许一层 RID 子目录。
            reason = "entry 必须形如 <rid>/provider(.exe)（只允许一层 RID 子目录）";
            return false;
        }

        if (!string.Equals(segments[0], rid, StringComparison.Ordinal))
        {
            reason = $"entry 首段 \"{segments[0]}\" 不等于 rid \"{rid}\"";
            return false;
        }

        var providerRoot = Path.GetFullPath(providerDirectory);
        var ridRoot = Path.Combine(providerRoot, rid);
        var candidate = Path.GetFullPath(Path.Combine(providerRoot, Path.Combine(segments)));

        if (!IsUnder(candidate, ridRoot))
        {
            reason = "entry 解析后越出 <id>/<rid>/ 目录";
            return false;
        }

        var resolved = ResolveLinkTarget(candidate);
        if (resolved is not null && !IsUnder(resolved, ridRoot))
        {
            reason = "entry 指向 <id>/<rid>/ 之外的符号链接";
            return false;
        }

        fullPath = candidate;
        return true;
    }

    /// <summary>判断 <paramref name="path"/> 是否严格位于 <paramref name="root"/> 之下（不相等也算界外）。</summary>
    public static bool IsUnder(string path, string root)
    {
        var normalizedRoot = Path.GetFullPath(root);
        var prefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;

        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>解析符号链接目标；不是链接或解析失败返回 null（交由上层按不存在处理）。</summary>
    private static string? ResolveLinkTarget(string path)
    {
        try
        {
            var info = new FileInfo(path);
            var target = info.ResolveLinkTarget(returnFinalTarget: true);
            return target?.FullName;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
