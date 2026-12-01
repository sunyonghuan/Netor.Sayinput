using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// manifest 读取端口（02 M17）。实现在 Infrastructure，Application 只依赖本接口向内，
/// 保持 R2/R3 的依赖方向。
/// </summary>
public interface IManifestSource
{
    /// <summary><c>speechs/</c> 根目录绝对路径。</summary>
    string SpeechsRoot { get; }

    /// <summary>枚举 <c>speechs/</c> 下的 provider 目录。根目录不存在时返回空列表，不抛。</summary>
    IReadOnlyList<string> EnumerateProviderDirectories();

    /// <summary>读取并解析单个 provider 目录的 manifest；只解析，不判定。</summary>
    ManifestReadResult Read(string providerDirectory);
}
