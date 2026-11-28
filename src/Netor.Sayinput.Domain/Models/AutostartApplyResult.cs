namespace Netor.Sayinput.Domain.Models;

/// <summary>开机自启注册或删除的结果。失败原因给设置页直接显示。</summary>
public sealed record AutostartApplyResult(bool Succeeded, string? FailureReason)
{
    public static AutostartApplyResult Ok() => new(true, null);

    public static AutostartApplyResult Fail(string reason) => new(false, reason);
}
