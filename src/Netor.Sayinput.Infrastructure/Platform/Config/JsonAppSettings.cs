using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Infrastructure.Platform.Config;

/// <summary>
/// IAppSettings 实现：加载、迁移、补齐缺失项、原子保存（07 §2.3 / §3.1）。
/// 迁移编排按 07 §2.3 流程图：不存在用默认 → 解析失败备份 .bad → 按版本迁移 → 补齐 → 写回。
/// </summary>
public sealed class JsonAppSettings : IAppSettings
{
    private const int CurrentSchemaVersion = 2;

    private readonly string _configPath;
    private readonly IReadOnlyList<IConfigMigrator> _migrators;
    private readonly ILogger<JsonAppSettings> _logger;

    private AppOptions _current;

    public JsonAppSettings(
        string configPath,
        IReadOnlyList<IConfigMigrator> migrators,
        ILogger<JsonAppSettings> logger)
    {
        _configPath = Path.GetFullPath(configPath);
        _migrators = migrators;
        _logger = logger;
        _current = Load();
    }

    public AppOptions Current => _current;

    public event EventHandler<AppOptions>? Changed;

    public async Task SaveAsync(AppOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);

        var serialized = JsonSerializer.SerializeToNode(options, AppOptionsJson.Context.AppOptions)!.AsObject();
        var merged = serialized;
        if (File.Exists(_configPath))
        {
            try
            {
                var existing = JsonNode.Parse(await File.ReadAllTextAsync(_configPath, ct))?.AsObject();
                if (existing is not null)
                {
                    // 已知配置以 options 为准，未知字段从现有文件递归保留。
                    merged = MergeDefaults(serialized, existing);
                }
            }
            catch (JsonException ex)
            {
                _logger.LogWarning(ex, "保存配置时无法解析现有 JSON，将覆盖为当前配置");
            }
        }

        await AtomicFileWriter.WriteAllTextAsync(
            _configPath,
            merged.ToJsonString(AppOptionsJson.Options),
            ct);
        _current = options;
        Changed?.Invoke(this, options);
    }

    public AppOptions Reload()
    {
        var next = Load();
        _current = next;
        Changed?.Invoke(this, next);
        return next;
    }

    private AppOptions Load()
    {
        if (!File.Exists(_configPath))
        {
            var defaults = new AppOptions();
            Write(defaults);
            return defaults;
        }

        string text;
        try
        {
            text = File.ReadAllText(_configPath);
        }
        catch (IOException ex)
        {
            _logger.LogError(ex, "读取配置失败，使用默认值");
            return FallbackToDefaults();
        }

        JsonObject json;
        try
        {
            json = JsonNode.Parse(text)?.AsObject() ?? new JsonObject();
        }
        catch (JsonException ex)
        {
            // 解析失败：备份 config.bad.json，用默认值启动（07 §2.3）。
            BackupAsBad();
            _logger.LogError(ex, "配置解析失败，已备份为 config.bad.json，使用默认值");
            var defaults = new AppOptions();
            Write(defaults);
            return defaults;
        }

        var version = ReadVersion(json);
        if (version > CurrentSchemaVersion)
        {
            // 版本过高：拒绝启动（07 §2.3）。
            throw new InvalidOperationException(
                $"配置 schema 版本 {version} 高于当前支持版本 {CurrentSchemaVersion}，拒绝启动");
        }

        if (version < CurrentSchemaVersion)
        {
            json = Migrate(json, version);
            if (json["schemaVersion"]?.GetValue<int>() != CurrentSchemaVersion)
            {
                // 迁移未达目标版本：备份记录告警，用默认值启动（07 §2.3）。
                BackupAsBad();
                _logger.LogWarning("配置迁移未达版本 {Version}，使用默认值", CurrentSchemaVersion);
                var defaults = new AppOptions();
                Write(defaults);
                return defaults;
            }
        }

        // 补齐缺失项，保留用户值（07 §2.3）。
        var merged = MergeDefaults(json, DefaultJson());
        if (!JsonObjectEquals(json, merged))
        {
            // 有新增项，补写回盘。
            WriteJson(merged);
        }

        return JsonSerializer.Deserialize(merged.ToJsonString(), AppOptionsJson.Context.AppOptions)
            ?? new AppOptions();
    }

    private JsonObject Migrate(JsonObject json, int fromVersion)
    {
        var current = json;
        var version = fromVersion;

        foreach (var migrator in _migrators.OrderBy(m => m.FromVersion))
        {
            if (migrator.FromVersion != version)
            {
                continue;
            }

            current = migrator.Migrate(current, _logger);
            version = migrator.ToVersion;
        }

        return current;
    }

    private void BackupAsBad()
    {
        var badPath = Path.Combine(Path.GetDirectoryName(_configPath)!, "config.bad.json");
        try
        {
            File.Copy(_configPath, badPath, overwrite: true);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "备份损坏配置失败");
        }
    }

    private AppOptions FallbackToDefaults()
    {
        var defaults = new AppOptions();
        Write(defaults);
        return defaults;
    }

    private void Write(AppOptions options)
    {
        WriteJson(JsonSerializer.SerializeToNode(options, AppOptionsJson.Context.AppOptions)!.AsObject());
    }

    private void WriteJson(JsonObject json)
    {
        AtomicFileWriter.WriteAllText(_configPath, json.ToJsonString(AppOptionsJson.Options));
    }

    private static JsonObject DefaultJson() =>
        JsonSerializer.SerializeToNode(new AppOptions(), AppOptionsJson.Context.AppOptions)!.AsObject();

    private static int ReadVersion(JsonObject json)
    {
        if (json.TryGetPropertyValue("schemaVersion", out var node) && node is not null)
        {
            return node.GetValue<int>();
        }

        // 旧版 Python 配置无 schemaVersion，视为 v1。
        return 1;
    }

    private static JsonObject MergeDefaults(JsonObject user, JsonObject defaults)
    {
        var merged = (JsonObject)user.DeepClone();

        foreach (var (key, defaultValue) in defaults)
        {
            if (merged.TryGetPropertyValue(key, out var existing) && existing is JsonObject userChild && defaultValue is JsonObject defaultChild)
            {
                merged[key] = MergeDefaults(userChild, defaultChild);
            }
            else if (!merged.ContainsKey(key))
            {
                merged[key] = defaultValue?.DeepClone();
            }
        }

        return merged;
    }

    private static bool JsonObjectEquals(JsonObject left, JsonObject right) =>
        string.Equals(
            left.ToJsonString(AppOptionsJson.Options),
            right.ToJsonString(AppOptionsJson.Options),
            StringComparison.Ordinal);
}
