using System.Reflection;

namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// 程序集引用方向测试（02 §2 R1–R4、08 §2 AT-01..04）。
/// </summary>
[TestClass]
public sealed class DependencyRuleTests
{
    [TestMethod]
    public void Domain_ShouldNotReferenceThirdParty()
    {
        var domain = Assembly.Load("Netor.Sayinput.Domain");
        var violations = domain.GetReferencedAssemblies()
            .Select(r => r.Name ?? string.Empty)
            .Where(name => !name.StartsWith("System.", StringComparison.Ordinal))
            .ToArray();

        Assert.AreEqual(
            0,
            violations.Length,
            "Domain 引用了非 System.* 程序集：" + string.Join(", ", violations));
    }

    [TestMethod]
    public void Application_ShouldOnlyReferenceDomain()
    {
        var application = Assembly.Load("Netor.Sayinput.Application");
        var violations = application.GetReferencedAssemblies()
            .Select(r => r.Name ?? string.Empty)
            .Where(name => name != "Netor.Sayinput.Domain"
                && !name.StartsWith("System.", StringComparison.Ordinal)
                && !name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal))
            .ToArray();

        Assert.AreEqual(
            0,
            violations.Length,
            "Application 引用了越界程序集：" + string.Join(", ", violations));
    }

    [TestMethod]
    public void Infrastructure_ShouldNotReferenceApplication()
    {
        var infrastructure = Assembly.Load("Netor.Sayinput.Infrastructure");
        var references = infrastructure.GetReferencedAssemblies()
            .Select(r => r.Name ?? string.Empty);

        Assert.IsFalse(
            references.Contains("Netor.Sayinput.Application"),
            "Infrastructure 不得引用 Application（依赖只能向内）");
    }

    [TestMethod]
    public void Desktop_ShouldNotReferenceWebView()
    {
        var desktop = Assembly.Load(RepoLayout.DesktopAssemblyName);

        var webViewReferences = desktop.GetReferencedAssemblies()
            .Where(r => (r.Name ?? string.Empty).Contains("WebView", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.AreEqual(
            0,
            webViewReferences.Length,
            "Desktop 引用了 WebView 相关程序集：" + string.Join(", ", webViewReferences.Select(r => r.Name)));

        var webViewTypes = desktop.GetTypes()
            .Where(t => t.FullName?.Contains("WebView", StringComparison.OrdinalIgnoreCase) == true)
            .ToArray();
        Assert.AreEqual(
            0,
            webViewTypes.Length,
            "Desktop 含 WebView 相关类型：" + string.Join(", ", webViewTypes.Select(t => t.FullName)));
    }
}
