using System.Reflection;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// AT-11：设置页字段映射的配置键与 AppOptions 属性树一致（05 §7 / 08 §2）。
/// 校验方向：05 §7 映射表中每个配置键都必须能解析到 AppOptions 的真实属性路径，
/// 防止设置页映射了已失效的配置键。正向「每个用户可配置属性都有控件」的完整覆盖
/// 需待设置页落地（T5.1）并区分「用户可配置 vs 内部项」后补充。
/// 三类键分别对待：
/// 1) 普通标量属性：路径必须精确命中 AppOptions 属性树；
/// 2) map 型配置（如 <c>provider.active.asr</c>）：前缀解析到字典属性即视为命中，
///    槽位键由字典语义决定，不是独立属性；
/// 3) 按供应商落盘的文件（含 <c>&lt;id&gt;</c> 占位符）：不在 AppOptions 内，
///    由 manifest 一致性测试与发布脚本校验，此处显式跳过。
/// </summary>
[TestClass]
public sealed class OptionsCoverageTests
{
    private static readonly string SettingsDoc =
        Path.Combine(RepoLayout.RootDirectory, "docs", "项目总纲", "策划", "05-界面与交互设计.md");

    [TestMethod]
    public void OptionsCoverage()
    {
        var mappedKeys = ReadMappedKeys();
        Assert.IsTrue(mappedKeys.Count >= 30, "设置页映射表应至少含 30 个配置键，实际 " + mappedKeys.Count);

        var appOptionPaths = BuildAppOptionPaths();

        var missing = mappedKeys
            .Where(key => !IsPerProviderFile(key))
            .Where(key => !appOptionPaths.ContainsKey(key) && !ResolvesToMap(appOptionPaths, key))
            .ToArray();

        Assert.AreEqual(
            0,
            missing.Length,
            "设置页映射表中以下配置键在 AppOptions 中不存在：" + string.Join(", ", missing));
    }

    /// <summary>含占位符的键指向按供应商落盘的文件，不属于 AppOptions 属性树。</summary>
    private static bool IsPerProviderFile(string key) => key.Contains('<');

    /// <summary>逐级回溯前缀，命中字典类型即认为该键由 map 语义承载。</summary>
    private static bool ResolvesToMap(IReadOnlyDictionary<string, string> paths, string key)
    {
        var segments = key.Split('.');
        for (var length = segments.Length - 1; length > 0; length--)
        {
            var prefix = string.Join('.', segments.Take(length));
            if (!paths.TryGetValue(prefix, out var typeName) || typeName is null)
            {
                continue;
            }

            if (typeName.Contains("Dictionary", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static IReadOnlyList<string> ReadMappedKeys()
    {
        var text = File.ReadAllText(SettingsDoc);
        var marker = "## 7. 设置页字段映射";
        var section = text[(text.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..];

        var keys = new List<string>();
        foreach (var rawLine in section.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith('|'))
            {
                continue;
            }

            var cells = line.Split('|');
            if (cells.Length < 4)
            {
                continue;
            }

            var keyCell = cells[2].Trim();
            if (keyCell.StartsWith('`') && keyCell.EndsWith('`'))
            {
                keys.Add(keyCell.Trim('`'));
            }
        }

        return keys;
    }

    private static IReadOnlyDictionary<string, string> BuildAppOptionPaths()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        CollectPaths(typeof(AppOptions), string.Empty, map);
        return map;
    }

    private static void CollectPaths(Type type, string prefix, Dictionary<string, string> map)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var name = Camel(property.Name);
            var path = prefix.Length == 0 ? name : prefix + "." + name;
            map[path] = property.PropertyType.FullName ?? property.PropertyType.Name;

            if (property.PropertyType.IsClass
                && property.PropertyType.Namespace?.StartsWith("Netor.Sayinput.Domain.Models", StringComparison.Ordinal) == true)
            {
                CollectPaths(property.PropertyType, path, map);
            }
        }
    }

    private static string Camel(string name) =>
        name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
}
