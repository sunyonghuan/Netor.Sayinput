using System.Text.Json.Serialization;

namespace Netor.Sayinput.Infrastructure.Reminders;

/// <summary>提醒文件的源生成上下文。键名用 camelCase，空字段省略。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ReminderStoreFile))]
[JsonSerializable(typeof(ReminderLogEntry))]
public partial class ReminderStoreJsonContext : JsonSerializerContext
{
}
