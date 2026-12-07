namespace Netor.Sayinput.Domain.Models;

/// <summary>程序自动更新。默认关闭，避免没有地址时访问网络。下载目录不是 models。</summary>
public sealed record UpdateOptions
{
    public bool Enabled { get; init; }

    public string FeedUrl { get; init; } = "";
}

/// <summary>远端更新清单。必须带校验和，否则拒绝下载。</summary>
public sealed record UpdateFeed
{
    public string Version { get; init; } = "";

    public string Url { get; init; } = "";

    public long Bytes { get; init; }

    public string Sha256 { get; init; } = "";

    /// <summary>
    /// 这份清单属于哪个发行卷（local / local-nocuda / online），空串表示不限制。
    /// <para>
    /// 三卷共用同一份二进制，但内容不同：线上卷升成本地卷会失去本地推理，本地卷升成线上卷会
    /// 多出一堆用不上的原生库。更新叠加是「只覆盖不删除」，跨卷升级还会留下半残缺目录，
    /// 所以变体必须匹配。留空则退回旧行为（不校验），便于尚未分卷部署的环境。
    /// </para>
    /// </summary>
    public string Edition { get; init; } = "";
}

/// <summary>已校验、等待重启安装的更新包。</summary>
public sealed record PendingUpdate
{
    public string Version { get; init; } = "";

    public string PackagePath { get; init; } = "";

    public string Sha256 { get; init; } = "";

    public long Bytes { get; init; }
}

/// <summary>已写入安装目录、尚未确认健康的一次安装。备份留着，失败可以回滚。</summary>
public sealed record AppliedUpdate
{
    public string Version { get; init; } = "";

    public string BackupDirectory { get; init; } = "";

    public string[] Created { get; init; } = [];
}

/// <summary>可以下载的一个新版本。</summary>
public sealed record UpdateOffer(string Version, string Url, long Bytes, string Sha256);

/// <summary>检查更新的结果。失败不抛出。</summary>
public sealed record UpdateCheckResult(UpdateCheckStatus Status, UpdateOffer? Offer, string Detail);

/// <summary>更新检查结论。</summary>
public enum UpdateCheckStatus
{
    Disabled,
    Unavailable,
    UpToDate,
    Available,
    Failed,
}

/// <summary>下载并校验后的结果。成功时包在用户数据 updates 下。</summary>
public sealed record UpdateDownloadResult(bool Succeeded, string Detail, string PackagePath);

/// <summary>安装或回滚的结果。</summary>
public sealed record UpdateApplyResult(bool Succeeded, bool RolledBack, string Detail);
