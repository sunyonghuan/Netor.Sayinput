using System.Security.Cryptography;

namespace Netor.Sayinput.Infrastructure.Platform.Update;

/// <summary>文件 SHA256，十六进制小写。只在清单或更新包要求时调用。</summary>
internal static class Sha256File
{
    public static string Compute(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
