using System.Reflection;

namespace Netor.Sayinput.Architecture.Tests;

/// <summary>
/// AT-01：Netor.Sayinput.Domain 引用的程序集必须全部以 System. 开头，
/// 不引用第三方、不引用 Avalonia / NAudio / LLamaSharp。
/// </summary>
[TestClass]
public sealed class DependencyRuleTests
{
    [TestMethod]
    public void Domain_ShouldNotReferenceThirdParty()
    {
        var domain = Assembly.Load("Netor.Sayinput.Domain");
        var references = domain.GetReferencedAssemblies();

        var violations = references
            .Select(r => r.Name ?? string.Empty)
            .Where(name => !name.StartsWith("System.", StringComparison.Ordinal))
            .ToArray();

        Assert.AreEqual(
            0,
            violations.Length,
            "Domain 引用了非 System.* 程序集：" + string.Join(", ", violations));
    }
}
