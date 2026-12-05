using System.Text.Json;
using System.Text.Json.Serialization;

namespace Netor.Sayinput.Providers.QianwenAsr;

/// <summary>
/// CLI 命令 <c>models</c>：返回内置的千问实时识别模型候选，供设置页「模型 ID」下拉填充
/// （05 §5.5、§6.3）。不建 WebSocket 会话、不访问服务端、不产生计费——
/// 百炼没有按接口类型过滤的模型查询接口，返回全量列表只会让用户选到不可用的模型。
/// </summary>
internal static class ModelsCommand
{
    private const int ExitOk = 0;
    private const int ExitConfigInvalid = 1;
    private const int ExitArgument = 2;

    public static Task<int> RunAsync(string[] args)
    {
        var configPath = Program.ReadConfigPath(args);
        if (string.IsNullOrWhiteSpace(configPath))
        {
            WriteResult(ok: false, message: "缺少 --config 参数", data: null);
            return Task.FromResult(ExitArgument);
        }

        // 模型列表是「改正错误模型」的入口：不能用会因模型不兼容而拒绝的校验。
        var (config, error) = QianwenConfig.Load(configPath, validateModel: false);
        if (config is null)
        {
            WriteResult(ok: false, message: error ?? "配置不可用", data: null);
            return Task.FromResult(ExitConfigInvalid);
        }

        var choices = QianwenModels.BuildChoices(config.Model);
        var message = "已返回 " + choices.Length + " 个可用模型";

        WriteResult(ok: true, message: message, data: new ModelsCommandData { Choices = choices });
        return Task.FromResult(ExitOk);
    }

    private static void WriteResult(bool ok, string message, ModelsCommandData? data)
    {
        var payload = new ModelsCommandResult { Ok = ok, Message = message, Data = data };
        var json = JsonSerializer.Serialize(payload, ModelsCommandJsonContext.Default.ModelsCommandResult);

        // Program 已把 Console.Out 重定向到 stderr，这里必须直接写原始 stdout。
        using var stdout = Console.OpenStandardOutput();
        stdout.Write(System.Text.Encoding.UTF8.GetBytes(json));
        stdout.WriteByte((byte)'\n');
        stdout.Flush();
    }
}

/// <summary><c>models</c> 的结果对象（05 §6.3）。</summary>
public sealed record ModelsCommandResult
{
    [JsonPropertyName("ok")]
    public required bool Ok { get; init; }

    [JsonPropertyName("message")]
    public required string Message { get; init; }

    [JsonPropertyName("data")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ModelsCommandData? Data { get; init; }
}

/// <summary>
/// <c>models</c> 的 <c>data</c>：只放候选值，<b>不得出现地址与密钥</b>（05 §6.3 硬性要求 4）。
/// </summary>
public sealed record ModelsCommandData
{
    [JsonPropertyName("choices")]
    public required ModelChoice[] Choices { get; init; }
}

/// <summary><c>models</c> 的结果 JSON 上下文，显式登记以满足 AOT 约束。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(ModelsCommandResult))]
[JsonSerializable(typeof(ModelsCommandData))]
[JsonSerializable(typeof(ModelChoice))]
[JsonSerializable(typeof(ModelChoice[]))]
public partial class ModelsCommandJsonContext : JsonSerializerContext
{
}
