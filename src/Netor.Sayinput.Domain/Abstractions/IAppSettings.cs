using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 强类型配置读写与迁移（04 §2.6）。实现由 Infrastructure 提供。
/// 本接口签名只依赖 BCL，保持 Domain 零第三方依赖。
/// </summary>
public interface IAppSettings
{
    /// <summary>当前生效配置（只读快照，record 不可变）。</summary>
    AppOptions Current { get; }

    /// <summary>原子保存（写临时文件后替换）。</summary>
    Task SaveAsync(AppOptions options, CancellationToken ct);

    /// <summary>重新加载并触发迁移。</summary>
    AppOptions Reload();

    /// <summary>配置变更通知。</summary>
    event EventHandler<AppOptions>? Changed;
}
