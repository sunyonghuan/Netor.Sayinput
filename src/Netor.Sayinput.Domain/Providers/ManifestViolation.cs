namespace Netor.Sayinput.Domain.Providers;

/// <summary>
/// manifest 校验失败项（05 §8）。规则号与文档表格逐条对应，文案面向用户。
/// 校验器不抛异常、不写日志，只返回本类型集合。
/// </summary>
public sealed record ManifestViolation
{
    public required int Rule { get; init; }

    public required string Message { get; init; }

    /// <summary>违规所在字段或路径片段，便于定位；不参与文案拼接。</summary>
    public string? Subject { get; init; }

    public override string ToString() =>
        Subject is null ? $"[{Rule}] {Message}" : $"[{Rule}] {Message}（{Subject}）";
}
