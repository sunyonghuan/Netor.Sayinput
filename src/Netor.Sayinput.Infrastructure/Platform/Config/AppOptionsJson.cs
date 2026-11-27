using System.Text.Encodings.Web;
using System.Text.Json;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Config;

/// <summary>
/// AppOptions 的 JSON 序列化选项（07 §3.1）：camelCase、2 空格缩进、中文不转义。
/// 复制源生成上下文的默认选项，再叠加 Encoder，满足 Native AOT 兼容（04 §4.4）。
/// </summary>
public static class AppOptionsJson
{
    public static AppOptionsJsonContext Context { get; } = new(CreateOptions());

    public static JsonSerializerOptions Options => Context.Options;

    private static JsonSerializerOptions CreateOptions() => new(AppOptionsJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
