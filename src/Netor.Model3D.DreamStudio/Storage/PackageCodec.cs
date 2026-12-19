using System.Text.Json;
using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Storage;

internal static class PackageCodec
{
    public const int CurrentSchemaVersion = PackageRules.CurrentSchemaVersion;
    public const string CurrentRig = PackageRules.CurrentRig;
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
        // 先只读版本号，决定按当前 v3 结构还是兼容旧版（v2 / v1）反序列化。
        using var probe = JsonDocument.Parse(data.ToArray());
        int version = probe.RootElement.ValueKind == JsonValueKind.Object &&
            probe.RootElement.TryGetProperty("schemaVersion", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
        if (version == CurrentSchemaVersion)
        {
            var pack = JsonSerializer.Deserialize(data, StudioJsonContext.Strict.StudioPackage)
                ?? throw new InvalidDataException("studio.json: null");
            PackageRules.Validate(pack);
            return new Decoded(pack, [], CurrentSchemaVersion);
        }
        if (version == 2)
        {
            var v2 = JsonSerializer.Deserialize(data, StudioJsonContext.Strict.StudioPackage)
                ?? throw new InvalidDataException("studio.json: null");
            PackageRules.Require(v2.Rig is "q-v1" or CurrentRig, $"rig: {v2.Rig}");
            var converted = v2 with { SchemaVersion = CurrentSchemaVersion, Rig = CurrentRig };
            PackageRules.Validate(converted);
            return new Decoded(converted, [], 2);
        }
        if (version != 1) throw new InvalidDataException($"schemaVersion: {version}");
        var legacy = JsonSerializer.Deserialize(data, StudioJsonContext.Strict.LegacyStudioPackage)
            ?? throw new InvalidDataException("studio.json: null");
        PackageRules.Require(legacy.Rig is "q-v1" or CurrentRig, $"rig: {legacy.Rig}");
        if (legacy.Characters is not { Length: > 0 }) throw new InvalidDataException("characters");
        var chosen = legacy.Characters.FirstOrDefault(c => c.Id == legacy.StartCharacter)
            ?? throw new InvalidDataException($"startCharacter: {legacy.StartCharacter}");
        var discarded = legacy.Characters.Where(c => c.Id != chosen.Id).Select(c => c.Name ?? c.Id).ToArray();
        var upgraded = new StudioPackage(CurrentSchemaVersion, CurrentRig, chosen, legacy.Parts, legacy.Outfits, legacy.Clips);
        PackageRules.Validate(upgraded);
        return new Decoded(upgraded, discarded, 1);
    }

    public static byte[] Encode(StudioPackage pack)
    {
        PackageRules.Validate(pack);
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(pack, StudioJsonContext.Strict.StudioPackage);
        PackageRules.Require(data.Length <= MaxBytes, "studio.json > 4 MiB");
        return data;
    }
}
