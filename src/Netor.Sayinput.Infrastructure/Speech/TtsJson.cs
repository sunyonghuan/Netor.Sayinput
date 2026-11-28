using System.Text.Json;
using System.Text.Json.Serialization;

namespace Netor.Sayinput.Infrastructure.Speech;

internal sealed record TtsRequestBody(string Text, string Mode);

/// <summary>远程合成请求体。只序列化，不记录到日志。</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(TtsRequestBody))]
internal partial class TtsJsonContext : JsonSerializerContext;

internal static class TtsJson
{
    public static byte[] Write(string text, bool preferOnline) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new TtsRequestBody(text, preferOnline ? "online" : "local"),
            TtsJsonContext.Default.TtsRequestBody);
}
