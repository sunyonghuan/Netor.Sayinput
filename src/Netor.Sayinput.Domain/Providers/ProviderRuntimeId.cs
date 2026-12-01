using System.Runtime.InteropServices;

namespace Netor.Sayinput.Domain.Providers;

/// <summary>
/// 当前进程的目标 RID（05 §3.2、S3）。映射固定五值，不读环境变量、不做启发式猜测。
/// </summary>
public static class ProviderRuntimeId
{
    /// <summary>
    /// 由 <see cref="RuntimeInformation"/> 判定当前 RID；无法映射时返回 null，
    /// 调用方按「不支持当前系统」处理。
    /// </summary>
    public static string? Current => Resolve(
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
        RuntimeInformation.IsOSPlatform(OSPlatform.OSX),
        RuntimeInformation.IsOSPlatform(OSPlatform.Linux),
        RuntimeInformation.ProcessArchitecture);

    /// <summary>纯函数形式，便于测试注入。</summary>
    public static string? Resolve(bool isWindows, bool isMacOs, bool isLinux, Architecture architecture) => architecture switch
    {
        Architecture.X64 when isWindows => "win-x64",
        Architecture.X64 when isMacOs => "osx-x64",
        Architecture.Arm64 when isMacOs => "osx-arm64",
        Architecture.X64 when isLinux => "linux-x64",
        Architecture.Arm64 when isLinux => "linux-arm64",
        _ => null,
    };
}
