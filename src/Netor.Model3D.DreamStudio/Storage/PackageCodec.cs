using System.Text.Json;
using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Storage;

internal static class PackageCodec
{
    public const int MaxBytes = 4 * 1024 * 1024;

    public static StudioPackage Defaults()
    {
        using var resource = typeof(PackageCodec).Assembly.GetManifestResourceStream("default.json")
            ?? throw new InvalidDataException("default.json");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        return Decode(buffer.ToArray());
    }

    public static StudioPackage Decode(ReadOnlySpan<byte> data)
    {
        PackageRules.Require(data.Length <= MaxBytes, "studio.json > 4 MiB");
        if (data.StartsWith("\uFEFF"u8)) data = data[3..];
        var pack = JsonSerializer.Deserialize(data, StudioJsonContext.Strict.StudioPackage)
            ?? throw new InvalidDataException("studio.json: null");
        PackageRules.Validate(pack);
        return pack;
    }

    public static byte[] Encode(StudioPackage pack)
    {
        PackageRules.Validate(pack);
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(pack, StudioJsonContext.Strict.StudioPackage);
        PackageRules.Require(data.Length <= MaxBytes, "studio.json > 4 MiB");
        return data;
    }
}
