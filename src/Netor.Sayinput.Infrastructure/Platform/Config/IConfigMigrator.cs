using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace Netor.Sayinput.Infrastructure.Platform.Config;

/// <summary>
/// 配置迁移器（M13，07 §2.4）。按 schema 版本把旧版配置迁移到新版。
/// 属 Infrastructure 内部实现细节，不放入 Domain.Abstractions（签名依赖 <see cref="ILogger"/>）。
/// </summary>
public interface IConfigMigrator
{
    int FromVersion { get; }

    int ToVersion { get; }

    JsonObject Migrate(JsonObject source, ILogger logger);
}
