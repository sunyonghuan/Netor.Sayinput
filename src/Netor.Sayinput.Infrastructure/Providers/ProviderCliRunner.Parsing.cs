using System.Text.Json;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// <see cref="ProviderCliRunner"/> 的输出解析部分：把子进程的退出码与 stdout 映射为
/// <see cref="ProviderCommandResult"/>（05 §6.3–§6.5），以及 stderr 进度行的格式解析（05 §6.4）。
/// 全部为无状态的纯函数，不接触进程与流。
/// </summary>
public sealed partial class ProviderCliRunner
{
    /// <summary>把退出码与 stdout 映射成结果（05 §6.5：<c>ok</c> 与退出码冲突以退出码为准）。</summary>
    private ProviderCommandResult BuildResult(ProviderCommand command, int exitCode, string stdout, int? lastProgress)
    {
        var trimmed = stdout.Trim();

        if (trimmed.Length == 0)
        {
            return new ProviderCommandResult
            {
                Ok = exitCode == 0,
                ExitCode = exitCode,
                Message = exitCode == 0 ? "命令已完成" : DescribeExitCode(exitCode),
                LastProgress = lastProgress,
            };
        }

        if (trimmed.Contains('\n', StringComparison.Ordinal))
        {
            return NonCompliant(exitCode, trimmed, "输出多行，不符合单行 JSON 契约", lastProgress);
        }

        try
        {
            using var document = JsonDocument.Parse(trimmed);
            var root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var okProp))
            {
                return NonCompliant(exitCode, trimmed, "输出缺少 ok 字段", lastProgress);
            }

            var okFromJson = okProp.ValueKind == JsonValueKind.True;
            var message = root.TryGetProperty("message", out var messageProp) && messageProp.ValueKind == JsonValueKind.String
                ? messageProp.GetString() ?? string.Empty
                : string.Empty;

            var data = new List<KeyValuePair<string, string>>();
            var choices = new List<ProviderEnumOption>();
            if (root.TryGetProperty("data", out var dataProp) && dataProp.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in dataProp.EnumerateObject())
                {
                    // data.choices 是「候选值协议」而不是普通展示字段，单独解析并在结果面板里隐去。
                    if (string.Equals(property.Name, ChoicesKey, StringComparison.Ordinal))
                    {
                        choices.AddRange(ParseChoices(property.Value));
                        continue;
                    }

                    data.Add(new KeyValuePair<string, string>(property.Name, DescribeValue(property.Value)));
                }
            }

            // 以退出码为准（05 §6.5）。
            var ok = exitCode == 0;

            if (okFromJson != (exitCode == 0))
            {
                _logger.LogWarning(
                    "供应商命令 {Name} 的 ok={Ok} 与退出码 {ExitCode} 冲突，按退出码判定",
                    command.Name,
                    okFromJson,
                    exitCode);
            }

            return new ProviderCommandResult
            {
                Ok = ok,
                ExitCode = exitCode,
                Message = string.IsNullOrWhiteSpace(message) ? DescribeExitCode(exitCode) : message,
                Data = data,
                Choices = choices,
                LastProgress = lastProgress,
            };
        }
        catch (JsonException)
        {
            return NonCompliant(exitCode, trimmed, "输出不是合法 JSON", lastProgress);
        }
    }

    private ProviderCommandResult NonCompliant(int exitCode, string stdout, string reason, int? lastProgress)
    {
        // 原样展示前 1 KB，但先脱敏（05 §6.3 第 3 条）。
        var preview = stdout.Length > TruncatedPreviewBytes
            ? stdout[..TruncatedPreviewBytes]
            : stdout;

        _logger.LogWarning("供应商命令输出不合规：{Reason}", reason);

        return new ProviderCommandResult
        {
            Ok = false,
            ExitCode = exitCode,
            Message = $"输出不合规：{reason}",
            Data = [new KeyValuePair<string, string>("原始输出", StderrRedactor.Redact(preview))],
            LastProgress = lastProgress,
        };
    }

    private static string DescribeValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => StderrRedactor.Redact(value.GetString()),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => "null",
        _ => value.GetRawText(),
    };

    /// <summary>
    /// <c>label</c> 缺省时用 <c>value</c>；空 <c>value</c> 与重复 <c>value</c> 直接跳过。
    /// 格式不符时返回空集而不是失败：命令本身成功了，拉不到候选只是没有下拉项。
    /// </summary>
    internal static IReadOnlyList<ProviderEnumOption> ParseChoices(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var options = new List<ProviderEnumOption>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("value", out var valueProp)
                || valueProp.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var id = valueProp.GetString();
            if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
            {
                continue;
            }

            var label = item.TryGetProperty("label", out var labelProp) && labelProp.ValueKind == JsonValueKind.String
                ? labelProp.GetString()
                : null;

            options.Add(new ProviderEnumOption
            {
                Value = id,
                Label = string.IsNullOrWhiteSpace(label) ? id : label,
            });
        }

        return options;
    }

    private static string DescribeExitCode(int exitCode) => exitCode switch
    {
        0 => "成功",
        1 => "配置不可用",
        2 => "参数错误",
        3 => "环境缺失",
        4 => "网络失败",
        _ => $"未知失败（退出码 {exitCode}）",
    };

    /// <summary>解析 <c>progress: &lt;0-100&gt; &lt;text&gt;</c>（05 §6.4）。格式不符按普通诊断处理。</summary>
    internal static bool TryParseProgress(string line, out int percent, out string text)
    {
        percent = 0;
        text = string.Empty;

        const string prefix = "progress:";
        if (!line.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        // 契约要求前缀后必须有空格（progress: <0-100> <text>）；缺空格的按普通诊断处理。
        var rest = line[prefix.Length..];
        if (rest.Length == 0 || rest[0] != ' ')
        {
            return false;
        }

        rest = rest.TrimStart();
        var space = rest.IndexOf(' ', StringComparison.Ordinal);
        var numberPart = space < 0 ? rest : rest[..space];

        if (!int.TryParse(numberPart, out var value) || value is < 0 or > 100)
        {
            return false;
        }

        percent = value;
        text = space < 0 ? string.Empty : rest[(space + 1)..];
        return true;
    }
}
