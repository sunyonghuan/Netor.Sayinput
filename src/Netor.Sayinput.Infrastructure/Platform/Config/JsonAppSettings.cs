using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Domain.Logic;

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
    private readonly bool _repairOnLoad;

    /// <summary>
    /// 首次运行的默认配置。来自安装目录的 edition.json 种子（07 §2.2.1），
    /// 没有种子时就是 <see cref="AppOptions"/> 自身的默认值。
    /// <para>
    /// 它在两处生效：config.json 不存在时直接写盘；config.json 存在但缺键时补这些值。
    /// 后者是必要的——种子把 <c>asr.engine</c> 改成 Provider 之后，只要把整套选项当作默认值，
    /// 旧配置里缺的键才会跟着种子走，而不是偷偷回到硬编码的进程内默认。
    /// </para>
    /// </summary>
    private readonly AppOptions _defaults;

    private AppOptions _current;

    /// <summary>
    /// 创建实例并加载配置。
    /// </summary>
    /// <param name="configPath">config.json 路径。</param>
    /// <param name="migrators">迁移器集合，按 <c>FromVersion</c> 顺序执行。</param>
    /// <param name="logger">日志。</param>
    /// <param name="repairOnLoad">
    /// 加载时是否做自愈（目前只有「引擎不读的供应商选择」，见 <see cref="ProviderSelectionCleanup"/>）。
    /// 默认 <see langword="true" />；程序引导阶段那次「只为拿日志目录」的预读传 <see langword="false" />——
    /// 那里的 logger 是空实现，若让它改盘，真正的写盘就发生在无日志上下文里，用户配置被改却无痕迹。
    /// 真正的实例由 DI 创建，带真实文件日志，由它完成自愈并留下记录。
    /// </param>
    /// <param name="firstRunDefaults">
    /// 首启默认配置，通常是 <see cref="EditionProfileReader"/> 从 edition.json 读到的种子。
    /// 只在用户配置不存在或不可用时生效，绝不覆盖已有 config.json。
    /// </param>
    public JsonAppSettings(
        string configPath,
        IReadOnlyList<IConfigMigrator> migrators,
        ILogger<JsonAppSettings> logger,
        bool repairOnLoad = true,
        AppOptions? firstRunDefaults = null)
    {
        _configPath = Path.GetFullPath(configPath);
        _migrators = migrators;
        _logger = logger;
        _repairOnLoad = repairOnLoad;
        _defaults = firstRunDefaults ?? new AppOptions();
        _current = Load();
    }

    public AppOptions Current => _current;

    public event EventHandler<AppOptions>? Changed;

    public async Task SaveAsync(AppOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);

        // 保存前先自愈：用户可能在设置页把引擎从供应商改回进程内，此时旧选择应一并落盘清掉，
        // 否则写进文件的仍是一条永不生效的选择，下次启动还得再清一次。
        var repaired = ProviderSelectionCleanup.Normalize(options, out _, out var clearedAsr, out var clearedRealtime);
        if (repaired is not null)
        {
            if (clearedAsr.Length > 0)
            {
                _logger.LogInformation(
                    "保存配置时清除残留的供应商选择：asr.engine={Engine} 不走（语音）供应商，已清空 provider.active.asr（原值 {Provider}）",
                    repaired.Asr.Engine,
                    clearedAsr);
            }

            if (clearedRealtime.Length > 0)
            {
                _logger.LogInformation(
                    "保存配置时清除残留的供应商选择：助理模式未启用，已清空 provider.active.realtime（原值 {Provider}）",
                    clearedRealtime);
            }
            options = repaired;
        }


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
                    merged = JsonOptionMerge.Merge(serialized, existing);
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
            // 首次运行：写发行版种子（本地版 / 线上版），而不是硬编码默认值。
            var defaults = _defaults;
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
            var defaults = _defaults;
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
                var defaults = _defaults;
                Write(defaults);
                return defaults;
            }
        }


        // 补齐缺失项，保留用户值（07 §2.3）。
        var merged = JsonOptionMerge.Merge(json, DefaultJson());
        var options = JsonSerializer.Deserialize(merged.ToJsonString(), AppOptionsJson.Context.AppOptions)
            ?? new AppOptions();

        // 自愈：引擎不会读取的供应商选择留在配置里只会误导（见 ProviderSelectionCleanup）。
        // 有清理就以清理结果为准回写一次；否则回到「补齐缺失项」的常规回写。
        if (_repairOnLoad)
        {
            var repaired = ProviderSelectionCleanup.Normalize(options, out _, out var clearedAsr, out var clearedRealtime);
            if (repaired is not null)
            {
                // 按实际被清的槽位分别记日志：只清 realtime 时不能写成清了 asr。
                if (clearedAsr.Length > 0)
                {
                    _logger.LogInformation(
                        "配置自愈：asr.engine={Engine} 不走语音供应商，已清空 provider.active.asr（原值 {Provider}）",
                        repaired.Asr.Engine,
                        clearedAsr);
                }

                if (clearedRealtime.Length > 0)
                {
                    _logger.LogInformation(
                        "配置自愈：助理模式未启用，已清空 provider.active.realtime（原值 {Provider}）",
                        clearedRealtime);
                }
                Write(repaired);
                return repaired;
            }
        }

        if (!JsonObjectEquals(json, merged))
        {
            // 有新增项，补写回盘。
            WriteJson(merged);
        }

        return options;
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
        var defaults = _defaults;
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

    /// <summary>
    /// 补齐缺失项用的默认 JSON。与「首次运行写什么」共用同一份种子：
    /// 旧配置缺 <c>asr.engine</c> 时，线上包应该补成 Provider，而不是回到硬编码的 InProcess。
    /// </summary>
    private JsonObject DefaultJson() =>
        JsonSerializer.SerializeToNode(_defaults, AppOptionsJson.Context.AppOptions)!.AsObject();


    private static int ReadVersion(JsonObject json)
    {
        if (json.TryGetPropertyValue("schemaVersion", out var node) && node is not null)
        {
            return node.GetValue<int>();
        }

        // 旧版 Python 配置无 schemaVersion，视为 v1。
        return 1;
    }

    private static bool JsonObjectEquals(JsonObject left, JsonObject right) =>
        string.Equals(
            left.ToJsonString(AppOptionsJson.Options),
            right.ToJsonString(AppOptionsJson.Options),
            StringComparison.Ordinal);
}
