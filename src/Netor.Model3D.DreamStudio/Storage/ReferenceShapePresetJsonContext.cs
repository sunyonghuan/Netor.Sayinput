using System.Text.Json;
using System.Text.Json.Serialization;

namespace Netor.Model3D.DreamStudio.Storage;

internal sealed record ReferenceShapePreset(int Version, string SourceSha256, Dictionary<string, double> Parameters);

[JsonSerializable(typeof(ReferenceShapePreset))]
[JsonSerializable(typeof(Dictionary<string, double>))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class ReferenceShapePresetJsonContext : JsonSerializerContext
{
    public static readonly ReferenceShapePresetJsonContext Strict = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    });
}
