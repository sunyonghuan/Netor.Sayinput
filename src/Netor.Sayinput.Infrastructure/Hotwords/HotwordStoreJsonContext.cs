using System.Text.Json.Serialization;

namespace Netor.Sayinput.Infrastructure.Hotwords;

/// <summary>hotwords.json 的源生成上下文。键名用 camelCase。</summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(HotwordStoreFile))]
public partial class HotwordStoreJsonContext : JsonSerializerContext
{
}
