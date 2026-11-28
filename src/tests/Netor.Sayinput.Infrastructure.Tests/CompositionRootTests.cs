using Microsoft.Extensions.DependencyInjection;
using Netor.Sayinput.Application.Pipeline;
using Netor.Sayinput.Application.StateMachine;
using Netor.Sayinput.Desktop.Composition;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Tests;

[TestClass]
public sealed class CompositionRootTests
{
    [TestMethod]
    public async Task Build_WithDefaults_ValidatesAndResolvesRegisteredServices()
    {
        var install = Path.Combine(Path.GetTempPath(), "sayinput-install-" + Guid.NewGuid().ToString("N"));
        var userData = Path.Combine(Path.GetTempPath(), "sayinput-userdata-" + Guid.NewGuid().ToString("N"));

        // 容器内有只实现 IAsyncDisposable 的单例（AudioCapture、进程内引擎），
        // 同步 Dispose() 会抛 "type only implements IAsyncDisposable"，因此这里必须 await using。
        await using var provider = (ServiceProvider)CompositionRoot.Build(new AppOptions(), install, userData);

        // 注册完整性：ValidateOnBuild 已在 Build 时校验，这里再验证关键服务可解析且为同一单例。
        var first = provider.GetRequiredService<IAppSettings>();
        var second = provider.GetRequiredService<IAppSettings>();
        Assert.AreSame(first, second);
        Assert.IsNotNull(first.Current);

        var machine = provider.GetRequiredService<AppStateMachine>();
        var loop = provider.GetRequiredService<PipelineHostedService>();
        Assert.AreSame(machine, provider.GetRequiredService<AppStateMachine>());
        Assert.AreSame(loop, provider.GetRequiredService<PipelineHostedService>());
        Assert.IsInstanceOfType<NullPipelineEffectSink>(provider.GetRequiredService<IPipelineEffectSink>());

        // 效果执行器已接线：主循环不会退化为只记录。
        Assert.IsInstanceOfType<PipelineEffectExecutor>(provider.GetRequiredService<IPipelineEffectExecutor>());
    }
}
