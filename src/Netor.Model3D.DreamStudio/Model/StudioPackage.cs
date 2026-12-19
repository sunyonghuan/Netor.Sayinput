namespace Netor.Model3D.DreamStudio.Model;

// 快照中的数组、字典只读；编辑时仅替换从根到编辑项的路径。
// schemaVersion 3（rig: q-v2）：工作包只含一个角色；旧版（1/2）工作包由 PackageCodec 读取时在内存中转换，不改写原文件。
internal sealed record StudioPackage(int SchemaVersion, string Rig, Character Character,
    Part[] Parts, Outfit[] Outfits, Clip[] Clips);

internal sealed record Character(string Id, string Name, string[] Wear, Dictionary<string, double>? Body = null)
{
    public float Size(string key) => (float)(Body?.GetValueOrDefault(key, 1) ?? 1);

    public Character Resize(string key, double value)
    {
        var body = new Dictionary<string, double>(Body ?? []);
        if (key == "legLength")
        {
            double scale = value * 2 / (Size("thighLength") + Size("calfLength"));
            body["thighLength"] = Math.Round(Size("thighLength") * scale, 5);
            body["calfLength"] = Math.Round(Size("calfLength") * scale, 5);
        }
        else body[key] = value;
        return this with { Body = body };
    }
}

internal sealed record Part(string Id, string[] Slots, string Shape, string Color,
    double? Width = null, int? Pleats = null, string? Name = null);
internal sealed record Outfit(string Id, string[] Wear, string? Name = null);
internal sealed record Clip(string Id, int DurationMs, Track[] Tracks, string? Name = null);
internal sealed record Track(string Channel, double[][] Keys);
