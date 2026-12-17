using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Infrastructure.Tests.Realtime;

/// <summary>
/// <see cref="IProviderConfigStore"/> 的最小测试替身：不读写磁盘，<see cref="GetConfigPath"/> 固定返回构造时给定的路径。
/// 供实时宿主工厂在测试中解析子进程 <c>serve --config</c> 参数使用。
/// </summary>
internal sealed class FakeProviderConfigStore : IProviderConfigStore
{
    private readonly string configPath;

    /// <param name="configPath">配置文件绝对路径，通常是夹具临时目录中已存在的 config.json。</param>
    public FakeProviderConfigStore(string configPath)
    {
        this.configPath = configPath;
    }

    /// <inheritdoc />
    public ProviderConfigSnapshot Read(ProviderDescriptor provider)
    {
        return new ProviderConfigSnapshot
        {
            Values = new Dictionary<string, object?>(),
            Existed = false,
        };
    }

    /// <inheritdoc />
    public bool TryWrite(ProviderDescriptor provider, IReadOnlyDictionary<string, object?> values, out string? error)
    {
        error = null;
        return true;
    }

    /// <inheritdoc />
    public string GetConfigPath(ProviderDescriptor provider) => configPath;
}
