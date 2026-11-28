using System.Text.Encodings.Web;
using System.Text.Json;

namespace Netor.Sayinput.Infrastructure.Reminders;

/// <summary>提醒文件的序列化选项。中文不转义。流水必须是一行一条。</summary>
public static class ReminderStoreJson
{
    public static ReminderStoreJsonContext Store { get; } = new(CreateStoreOptions());

    public static ReminderStoreJsonContext Log { get; } = new(CreateLogOptions());

    private static JsonSerializerOptions CreateStoreOptions() => new(ReminderStoreJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    private static JsonSerializerOptions CreateLogOptions() => new(ReminderStoreJsonContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };
}
