using Microsoft.Extensions.DependencyInjection;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Desktop.Composition;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class CompositionRootTests
{
    [TestMethod]
    public void Build_WithDefaults_ValidatesAndResolvesRegisteredServices()
    {
        var install = Path.Combine(Path.GetTempPath(), "sayinput-install-" + Guid.NewGuid().ToString("N"));
        var userData = Path.Combine(Path.GetTempPath(), "sayinput-userdata-" + Guid.NewGuid().ToString("N"));

        using var provider = (ServiceProvider)CompositionRoot.Build(new AppOptions(), install, userData);

        // 注册完整性：ValidateOnBuild 已在 Build 时校验，这里再验证关键服务可解析且为同一单例。
        var first = provider.GetRequiredService<IAppSettings>();
        var second = provider.GetRequiredService<IAppSettings>();
        Assert.AreSame(first, second);
        Assert.IsNotNull(first.Current);

        // 配置应在用户数据目录落地：JsonAppSettings 首次加载会写入默认 config.json。
        Assert.IsTrue(File.Exists(Path.Combine(userData, "config.json")));
    }
}
