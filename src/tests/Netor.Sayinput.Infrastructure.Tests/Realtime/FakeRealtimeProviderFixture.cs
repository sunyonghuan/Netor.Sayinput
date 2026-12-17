using System.Text.Json;
using System.Text.Json.Serialization;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;
using Netor.Sayinput.Infrastructure.Providers;

namespace Netor.Sayinput.Infrastructure.Tests.Realtime;

/// <summary>
/// 实时宿主集成测试夹具：启动本地假上游，并在临时目录中模拟
/// <c>speechs/qwen-realtime/</c>（manifest 原文 + 已构建的 Provider 入口 + config.json），
/// 用真实 <see cref="ManifestReader"/> 解析出描述符。仅供测试使用，不连接外网。
/// </summary>
internal sealed class FakeRealtimeProviderFixture : IAsyncDisposable
{
    private const int MaxRootSearchLevels = 6;

    private static readonly string[] ProviderBinaries =
    [
        "QwenRealtime.exe",
        "QwenRealtime.dll",
        "QwenRealtime.deps.json",
        "QwenRealtime.runtimeconfig.json",
    ];

    private readonly FakeUpstreamServer upstream;
    private readonly string tempRoot;

    private FakeRealtimeProviderFixture(FakeUpstreamServer upstream, string tempRoot, ProviderDescriptor descriptor)
    {
        this.upstream = upstream;
        this.tempRoot = tempRoot;
        DirectoryPath = Path.Combine(tempRoot, ProviderId);
        Registry = new StubProviderRegistry(descriptor);
        ConfigStore = new FakeProviderConfigStore(Path.Combine(DirectoryPath, "config.json"));
    }

    /// <summary>夹具模拟的供应商 id，与仓库 <c>speechs/qwen-realtime/manifest.json</c> 一致。</summary>
    public string ProviderId => "qwen-realtime";

    /// <summary>最小假注册表：只含本夹具的描述符，活动槽位恒为 null。</summary>
    public IProviderRegistry Registry { get; }

    /// <summary>
    /// 最小配置存储替身：<see cref="IProviderConfigStore.GetConfigPath"/> 固定指向本夹具临时目录中已写好的
    /// <c>config.json</c>，使真实 Provider 子进程按 <c>serve --config</c> 连接到假上游。
    /// </summary>
    public IProviderConfigStore ConfigStore { get; }

    /// <summary>模拟的 <c>speechs/qwen-realtime/</c> 目录绝对路径（含 manifest、win-x64、config.json）。</summary>
    public string DirectoryPath { get; }

    /// <summary>假上游地址，形如 <c>ws://127.0.0.1:{port}/</c>。</summary>
    public string UpstreamEndpoint => upstream.Endpoint;

    /// <summary>假上游服务端，供测试读写 WebSocket 报文。</summary>
    public FakeUpstreamServer Upstream => upstream;

    /// <summary>
    /// 启动假上游并搭建临时 provider 目录。
    /// 前置条件：已构建 <c>Netor.Sayinput.Providers.QwenRealtime</c>（Debug / net10.0）。
    /// </summary>
    public static async Task<FakeRealtimeProviderFixture> StartAsync(CancellationToken ct)
    {
        FakeUpstreamServer upstream = await FakeUpstreamServer.StartAsync(ct).ConfigureAwait(false);

        string tempRoot = Path.Combine(
            Path.GetTempPath(),
            "sayinput-rt-host-tests",
            Guid.NewGuid().ToString("N"));
        string providerDir = Path.Combine(tempRoot, "qwen-realtime");

        try
        {
            string repoRoot = FindRepositoryRoot();
            BuildProviderDirectory(repoRoot, providerDir, upstream.Endpoint);

            ManifestReadResult result = new ManifestReader(tempRoot).Read(providerDir);
            if (!result.IsSuccess || result.Descriptor is null)
            {
                throw new InvalidOperationException(
                    $"临时 manifest.json 解析失败：{result.Error ?? "未知原因"}");
            }

            return new FakeRealtimeProviderFixture(upstream, tempRoot, result.Descriptor);
        }
        catch
        {
            await upstream.DisposeAsync().ConfigureAwait(false);
            TryDeleteDirectory(tempRoot);
            throw;
        }
    }

    /// <summary>停止假上游并删除临时目录；忽略删除时的 IO 与权限异常，幂等。</summary>
    public async ValueTask DisposeAsync()
    {
        await upstream.DisposeAsync().ConfigureAwait(false);
        TryDeleteDirectory(tempRoot);
    }

    /// <summary>
    /// 从 <see cref="AppContext.BaseDirectory"/> 向上逐级查找仓库根
    ///（以 <c>speechs/qwen-realtime/manifest.json</c> 为标志），最多向上 6 级。
    /// </summary>
    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i <= MaxRootSearchLevels && dir is not null; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "speechs", "qwen-realtime", "manifest.json");
            if (File.Exists(candidate))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException(
            $"从「{AppContext.BaseDirectory}」向上最多 {MaxRootSearchLevels} 级未找到 " +
            "speechs/qwen-realtime/manifest.json，无法定位仓库根；请在仓库内运行测试。");
    }

    /// <summary>复制 manifest 原文与 Provider 构建产物，并写入指向假上游的 config.json。</summary>
    private static void BuildProviderDirectory(string repoRoot, string providerDir, string endpoint)
    {
        var winX64 = Directory.CreateDirectory(Path.Combine(providerDir, "win-x64"));

        File.Copy(
            Path.Combine(repoRoot, "speechs", "qwen-realtime", "manifest.json"),
            Path.Combine(providerDir, "manifest.json"));

        string binDir = Path.Combine(
            repoRoot,
            "src",
            "providers",
            "Netor.Sayinput.Providers.QwenRealtime",
            "bin",
            "Debug",
            "net10.0");
        foreach (string name in ProviderBinaries)
        {
            string source = Path.Combine(binDir, name);
            if (!File.Exists(source))
            {
                throw new InvalidOperationException(
                    $"未找到 Provider 构建产物「{source}」；请先构建 " +
                    "src/providers/Netor.Sayinput.Providers.QwenRealtime（Debug / net10.0）。");
            }

            File.Copy(source, Path.Combine(winX64.FullName, name));
        }

        string configJson = JsonSerializer.Serialize(
            new ProviderConfigJson
            {
                Endpoint = endpoint,
                ApiKey = "test-key",
                Model = "qwen-realtime-test",
                VoiceId = "Cherry",
            },
            FixtureJsonContext.Default.ProviderConfigJson);
        File.WriteAllText(Path.Combine(providerDir, "config.json"), configJson);
    }

    /// <summary>尽力删除临时目录；IO 与权限异常静默忽略。</summary>
    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响测试结果。
        }
        catch (UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响测试结果。
        }
    }

    /// <summary>只含单个描述符的最小注册表实现：不扫描磁盘、不维护活动项。</summary>
    private sealed class StubProviderRegistry : IProviderRegistry
    {
        private readonly RegisteredProvider[] providers;

        public StubProviderRegistry(ProviderDescriptor descriptor)
        {
            providers =
            [
                new RegisteredProvider
                {
                    Descriptor = descriptor,
                    Availability = ProviderAvailability.Available,
                },
            ];
        }

        public IReadOnlyList<RegisteredProvider> Scan() => providers;

        public IReadOnlyList<RegisteredProvider> Providers => providers;

        public ProviderDescriptor? Active(ProviderSlot slot) => null;

        public void SetActive(ProviderSlot slot, string? providerId)
        {
            // 夹具不维护活动槽位。
        }
    }

    /// <summary>config.json 的写入模型，字段名与 Provider 读取端（CliSupport）一致。</summary>
    internal sealed record ProviderConfigJson
    {
        public string Endpoint { get; init; } = string.Empty;

        public string ApiKey { get; init; } = string.Empty;

        public string Model { get; init; } = string.Empty;

        public string VoiceId { get; init; } = string.Empty;
    }
}

/// <summary>夹具专用源生成 JSON 上下文（AOT 兼容，不走反射）。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(FakeRealtimeProviderFixture.ProviderConfigJson))]
internal sealed partial class FixtureJsonContext : JsonSerializerContext;
