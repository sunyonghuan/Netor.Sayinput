using System.Text.Json;
using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Storage;

internal static class PackageCodec
{
    public const int MaxBytes = 4 * 1024 * 1024;

    /// <summary>解码结果；Discarded 是读取旧版多角色包时被舍弃的角色名；SourceVersion 是文件里写的原始版本号。</summary>
    public sealed record Decoded(StudioPackage Package, string[] Discarded, int SourceVersion);

    public static StudioPackage Defaults()
    {
        using var resource = typeof(PackageCodec).Assembly.GetManifestResourceStream("default.json")
            ?? throw new InvalidDataException("default.json");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        return Decode(buffer.ToArray()).Package;
    }

    public static Decoded Decode(ReadOnlySpan<byte> data)
    {
        PackageRules.Require(data.Length <= MaxBytes, "studio.json > 4 MiB");
        if (data.StartsWith("\uFEFF"u8)) data = data[3..];
        // 先只读版本号，决定按新结构还是旧结构反序列化。
        using var probe = JsonDocument.Parse(data.ToArray());
        int version = probe.RootElement.ValueKind == JsonValueKind.Object &&
            probe.RootElement.TryGetProperty("schemaVersion", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
        if (version == 2)
        {
            var pack = JsonSerializer.Deserialize(data, StudioJsonContext.Strict.StudioPackage)
                ?? throw new InvalidDataException("studio.json: null");
            PackageRules.Validate(pack);
            return new Decoded(pack, [], 2);
        }
        if (version != 1) throw new InvalidDataException($"schemaVersion: {version}");
        var legacy = JsonSerializer.Deserialize(data, StudioJsonContext.Strict.LegacyStudioPackage)
            ?? throw new InvalidDataException("studio.json: null");
        if (legacy.Characters is not { Length: > 0 }) throw new InvalidDataException("characters");
        var chosen = legacy.Characters.FirstOrDefault(c => c.Id == legacy.StartCharacter)
            ?? throw new InvalidDataException($"startCharacter: {legacy.StartCharacter}");
        var discarded = legacy.Characters.Where(c => c.Id != chosen.Id).Select(c => c.Name ?? c.Id).ToArray();
        var converted = new StudioPackage(2, legacy.Rig, chosen, legacy.Parts, legacy.Outfits, legacy.Clips);
        PackageRules.Validate(converted);
        return new Decoded(converted, discarded, 1);
    }

    public static byte[] Encode(StudioPackage pack)
    {
        PackageRules.Validate(pack);
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(pack, StudioJsonContext.Strict.StudioPackage);
        PackageRules.Require(data.Length <= MaxBytes, "studio.json > 4 MiB");
        return data;
    }
}
