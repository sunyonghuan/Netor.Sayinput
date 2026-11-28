using System.Text.Json.Serialization;

namespace Netor.Sayinput.Desktop.History;

/// <summary>历史行的源生成上下文。反序列化必须传入此上下文，不能靠运行时反射。</summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = false)]
[JsonSerializable(typeof(HistoryRecord))]
public partial class HistoryJsonContext : JsonSerializerContext
{
}
