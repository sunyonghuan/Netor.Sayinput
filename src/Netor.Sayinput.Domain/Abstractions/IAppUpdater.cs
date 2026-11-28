using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 程序自动更新。包只写到用户数据 updates，不碰 models。
/// 检查和下载失败不抛出；安装失败由实现回滚。
/// </summary>
public interface IAppUpdater
{
    bool HasPending { get; }

    Task<UpdateCheckResult> CheckAsync(CancellationToken ct);

    Task<UpdateDownloadResult> DownloadAsync(UpdateOffer offer, CancellationToken ct);

    UpdateApplyResult ApplyPending();

    UpdateApplyResult RollbackLast();

    void MarkHealthy();
}
