namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// AT-06：禁止 Service Locator。除组合根（CompositionRoot 与 Composition 目录的注册扩展）外，
/// 生产源码不得出现 IServiceProvider 的 GetService / GetServices / GetRequiredService 调用。
/// </summary>
[TestClass]
public sealed class ServiceLocatorTests
{
    private static readonly string[] ProbeTokens = [".GetService<", ".GetService(", ".GetServices<", ".GetRequiredService<"];

    [TestMethod]
    public void NoServiceLocator()
    {
        var violations = RepoLayout.ProductionProjects
            .SelectMany(RepoLayout.SourceFiles)
            .Where(f => !IsCompositionRoot(f))
            .Where(f => ProbeTokens.Any(t => File.ReadAllText(f).Contains(t, StringComparison.Ordinal)))
            .ToArray();

        Assert.AreEqual(
            0,
            violations.Length,
            "组合根之外存在 Service Locator 调用：" + string.Join(", ", violations.Select(Path.GetFileName)));
    }

    private static bool IsCompositionRoot(string file)
    {
        var normalized = file.Replace('\\', '/');
        return normalized.Contains("/Composition/", StringComparison.Ordinal)
            || normalized.EndsWith("/CompositionRoot.cs", StringComparison.Ordinal);
    }
}
