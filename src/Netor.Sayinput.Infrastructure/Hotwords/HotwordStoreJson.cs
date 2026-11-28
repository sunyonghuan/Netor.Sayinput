using System.Text.Encodings.Web;
using System.Text.Json;

namespace Netor.Sayinput.Infrastructure.Hotwords;

/// <summary>历史热词文件的序列化选项。中文不转义，满足 Native AOT。</summary>
public static class HotwordStoreJson
{
    public static HotwordStoreJsonContext Context { get; } = new(CreateOptions());

    private static JsonSerializerOptions CreateOptions() => new(HotwordStoreJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
