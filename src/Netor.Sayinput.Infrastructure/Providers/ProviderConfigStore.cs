using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Providers;

namespace Netor.Sayinput.Infrastructure.Providers;

/// <summary>
/// provider 配置读写（07 §4.7、05 §7）。扁平 map，UTF-8 无 BOM，小驼峰键名。
/// 缺键取 manifest 默认值且**不写回**；未知键原样保留；写入走临时文件 + 原子替换。
/// </summary>
public sealed class ProviderConfigStore : IProviderConfigStore
{
    private readonly string _providersRoot;
    private readonly ILogger<ProviderConfigStore> _logger;

    public ProviderConfigStore(ProviderPaths paths, ILogger<ProviderConfigStore> logger)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _providersRoot = paths.ProvidersRoot;
        _logger = logger;
    }

    public string GetConfigPath(ProviderDescriptor provider) =>
        Path.Combine(_providersRoot, provider.Id, "config.json");

    public ProviderConfigSnapshot Read(ProviderDescriptor provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        var path = GetConfigPath(provider);
        var defaults = BuildDefaults(provider);

        if (!File.Exists(path))
        {
            // 首次使用：以 manifest 默认值生成一份并落盘（05 §7.2）。
            TryWriteRaw(path, defaults, out _);
            return new ProviderConfigSnapshot { Values = defaults, Existed = false };
        }

        Dictionary<string, JsonElement>? raw;
        try
        {
            var bytes = File.ReadAllBytes(path);
            raw = JsonSerializer.Deserialize(bytes, ProviderJsonContext.Default.DictionaryStringJsonElement);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "供应商 {Id} 配置读取失败，按默认值处理", provider.Id);
            return new ProviderConfigSnapshot { Values = defaults, Existed = true };
        }
        catch (JsonException ex)
        {
            return ResetBrokenConfig(provider, path, defaults, ex);
        }

        if (raw is null)
        {
            return new ProviderConfigSnapshot { Values = defaults, Existed = true };
        }

        var values = new Dictionary<string, object?>(raw.Count + provider.Fields.Count, StringComparer.Ordinal);
        var declaredKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var field in provider.Fields)
        {
            declaredKeys.Add(field.Key);

            if (raw.TryGetValue(field.Key, out var stored)
                && ProviderConfigBinder.TryBind(field, stored, out var bound, out var error))
            {
                values[field.Key] = bound;
                continue;
            }

            if (raw.TryGetValue(field.Key, out _))
            {
                _logger.LogWarning(
                    "供应商 {Id} 的字段 {Key} 存储值类型不符，改用 manifest 默认值",
                    provider.Id,
                    field.Key);
            }

            values[field.Key] = ProviderConfigBinder.DefaultFor(field);
        }

        // 未知键原样保留（05 §7.1），不删除、不改写。
        foreach (var (key, element) in raw)
        {
            if (!declaredKeys.Contains(key))
            {
                values[key] = element;
            }
        }

        return new ProviderConfigSnapshot { Values = values, Existed = true };
    }

    public bool TryWrite(ProviderDescriptor provider, IReadOnlyDictionary<string, object?> values, out string? error)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(values);

        var path = GetConfigPath(provider);
        var payload = new Dictionary<string, JsonElement>(values.Count, StringComparer.Ordinal);
        var declared = provider.Fields.ToDictionary(f => f.Key, f => f, StringComparer.Ordinal);

        foreach (var (key, value) in values)
        {
            if (declared.TryGetValue(key, out var field))
            {
                if (!ProviderConfigBinder.TryWrite(field, value, out var element, out var reason))
                {
                    error = $"字段 {key} 写入失败：{reason}";
                    return false;
                }

                payload[key] = element;
                continue;
            }

            // 未知键：已是 JsonElement 则原样送回，其余按已登记类型转换（不做反射序列化）。
            if (!ProviderConfigBinder.TryToElement(value, out var unknown, out var unknownReason))
            {
                error = $"字段 {key} 写入失败：{unknownReason}";
                return false;
            }

            payload[key] = unknown;
        }

        return TryWriteRaw(path, payload, out error);
    }

    private bool TryWriteRaw(string path, Dictionary<string, object?> values, out string? error)
    {
        var payload = new Dictionary<string, JsonElement>(values.Count, StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            if (!ProviderConfigBinder.TryToElement(value, out var element, out var reason))
            {
                error = $"字段 {key} 写入失败：{reason}";
                return false;
            }

            payload[key] = element;
        }

        return TryWriteRaw(path, payload, out error);
    }

    /// <summary>临时文件 + 原子替换（05 §7.2）。禁止原地截断，Kill 可能随时发生。</summary>
    private bool TryWriteRaw(string path, Dictionary<string, JsonElement> payload, out string? error)
    {
        error = null;
        var temp = path + ".tmp";

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(payload, ProviderJsonContext.Default.DictionaryStringJsonElement);
            File.WriteAllBytes(temp, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json));

            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (IOException ex)
        {
            error = $"配置写入失败：{ex.Message}";
            _logger.LogWarning(ex, "供应商配置写入失败：{Path}", path);
            TryDelete(temp);
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            error = $"配置写入失败：{ex.Message}";
            _logger.LogWarning(ex, "供应商配置无权写入：{Path}", path);
            TryDelete(temp);
            return false;
        }
    }

    private ProviderConfigSnapshot ResetBrokenConfig(
        ProviderDescriptor provider,
        string path,
        Dictionary<string, object?> defaults,
        JsonException cause)
    {
        var backup = Path.Combine(Path.GetDirectoryName(path)!, "config.bad.json");
        _logger.LogWarning(cause, "供应商 {Id} 配置损坏，已备份为 config.bad.json 并以默认值重建", provider.Id);

        try
        {
            File.Move(path, backup, overwrite: true);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "损坏配置备份失败：{Path}", path);
        }

        TryWriteRaw(path, defaults, out _);

        return new ProviderConfigSnapshot
        {
            Values = defaults,
            Existed = true,
            WasReset = true,
            BackupPath = backup,
        };
    }

    private static Dictionary<string, object?> BuildDefaults(ProviderDescriptor provider)
    {
        var defaults = new Dictionary<string, object?>(provider.Fields.Count, StringComparer.Ordinal);
        foreach (var field in provider.Fields)
        {
            defaults[field.Key] = ProviderConfigBinder.DefaultFor(field);
        }

        return defaults;
    }

    private void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException ex)
        {
            _logger.LogDebug(ex, "临时文件清理失败：{Path}", path);
        }
    }
}
