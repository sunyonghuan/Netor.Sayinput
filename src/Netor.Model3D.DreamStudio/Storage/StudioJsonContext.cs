using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Netor.Model3D.DreamStudio.Model;

namespace Netor.Model3D.DreamStudio.Storage;

[JsonSerializable(typeof(StudioPackage))]
[JsonSerializable(typeof(LegacyStudioPackage))]
[JsonSerializable(typeof(Character))]
[JsonSerializable(typeof(Character[]))]
[JsonSerializable(typeof(Part))]
[JsonSerializable(typeof(Part[]))]
[JsonSerializable(typeof(Outfit))]
[JsonSerializable(typeof(Outfit[]))]
[JsonSerializable(typeof(Clip))]
[JsonSerializable(typeof(Clip[]))]
[JsonSerializable(typeof(Track))]
[JsonSerializable(typeof(Track[]))]
[JsonSerializable(typeof(BodyProfile))]
[JsonSerializable(typeof(BodyProportions))]
[JsonSerializable(typeof(BodyContourSection))]
[JsonSerializable(typeof(BodyContourSection[]))]
[JsonSerializable(typeof(BodySculptParams))]
[JsonSerializable(typeof(double[][]))]
[JsonSerializable(typeof(double[]))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(Dictionary<string, double>))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class StudioJsonContext : JsonSerializerContext
{
    public static readonly StudioJsonContext Strict = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    });
}

// schemaVersion 1 的只读结构，仅用于读取旧版多角色包并转换为单角色包。
internal sealed record LegacyStudioPackage(int SchemaVersion, string Rig, string StartCharacter,
    Character[] Characters, Part[] Parts, Outfit[] Outfits, Clip[] Clips);
