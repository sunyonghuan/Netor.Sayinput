using System.Security.Cryptography;

namespace Netor.Model3D.DreamStudio.Rendering;

internal static class DefaultSkin
{
    private static readonly Lazy<byte[]?> Resource = new(Load);

    internal static byte[]? Png => Resource.Value;

    private static byte[]? Load()
    {
        using var stream = typeof(DefaultSkin).Assembly.GetManifestResourceStream("DreamStudio.skin.png");
        if (stream is null || stream.Length is <= 0 or > TextureStore.MaxFileBytes) return null;
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        return bytes;
    }

    // 仅识别两版逐字节一致的 512px 程序底图；不按尺寸、文件名或肤色猜测用户资产。
    internal static bool IsLegacySeed(byte[] data) => (data.Length is 32593 or 31448) &&
        Convert.ToHexString(SHA256.HashData(data)) is
            "BC8FCBAB291F43758DDD6E3AD31BEACDCBF1CFE2DE303C3C407FBFFF11A6E722" or
            "AC7EF7BD67D49DC9F5CF7EF5297F39D925B5DFCB087E4C030C1F25242FCE6657";
}
