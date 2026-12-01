using System.Text.Json;

namespace Netor.Sayinput.Providers.Echo;

/// <summary>
/// CLI 命令 <c>ping</c>：stdout 只输出单行结果 JSON（05 §6.3），日志走 stderr。
/// 退出码按 05 §6.5：0 成功、2 参数错误。echo 不做真实探测，恒返回 ok。
/// </summary>
internal static class PingCommand
{
    public static Task<int> RunAsync(string[] args)
    {
        var configPath = Program.ReadConfigPath(args);
        if (string.IsNullOrWhiteSpace(configPath))
        {
            WriteResult(ok: false, message: "缺少 --config 参数");
            return Task.FromResult(2);
        }

        WriteResult(ok: true, message: "echo provider 可用", extra: configPath);
        return Task.FromResult(0);
    }

    private static void WriteResult(bool ok, string message, string? extra = null)
    {
        // 用源生成的强类型序列化，保证转义正确；单行、无 BOM。
        var payload = new EchoCommandResult
        {
            Ok = ok,
            Message = message,
            Data = extra is null ? null : new EchoCommandData { ConfigPath = extra },
        };

        var json = JsonSerializer.Serialize(payload, EchoCommandJsonContext.Default.EchoCommandResult);

        // stdout 只允许这一行；Program 已把 Console.Out 重定向到 stderr，这里必须直接写原始 stdout。
        using var stdout = Console.OpenStandardOutput();
        var bytes = System.Text.Encoding.UTF8.GetBytes(json);
        stdout.Write(bytes);
        stdout.WriteByte((byte)'\n');
        stdout.Flush();
    }
    }
