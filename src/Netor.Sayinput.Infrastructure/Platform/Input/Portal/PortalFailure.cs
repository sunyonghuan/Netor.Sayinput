namespace Netor.Sayinput.Infrastructure.Platform.Input.Portal;

/// <summary>门户不可用的类别。修法不同，用户可见文案必须分开。</summary>
internal enum PortalFailureKind
{
    /// <summary>用户拒绝了授权，或授权没生效。修法：去系统弹窗里点允许。</summary>
    PermissionRequired,

    /// <summary>门户服务不存在或版本不支持（没装 xdg-desktop-portal，或缺少 RemoteDesktop 接口）。</summary>
    Unsupported,

    /// <summary>等待回复超时、连接断开等运行期故障。修法：稍后重试。</summary>
    Unavailable,
}

/// <summary>
/// 门户调用失败。消息必须能直接给用户看：Wayland 上「注入不了」的原因几乎都在这里，
/// 报「找不到目标输入框」会把用户引去查焦点，与真实原因无关。
/// </summary>
internal sealed class PortalUnavailableException : Exception
{
    public PortalUnavailableException(PortalFailureKind kind, string message, Exception? inner = null)
        : base(message, inner) =>
        Kind = kind;

    public PortalFailureKind Kind { get; }
}

/// <summary>门户 Response 信号：<c>0</c> 成功、<c>1</c> 用户取消、<c>2</c> 其他失败。</summary>
internal readonly record struct PortalResponse(int Code, IReadOnlyList<DBusVariant> Results)
{
    public bool IsSuccess => Code == 0;

    public string? GetString(string key) =>
        Results.FirstOrDefault(item => item.Key == key).Value as string;

    public uint GetUInt32(string key) =>
        Results.FirstOrDefault(item => item.Key == key).Value is uint value ? value : 0u;

    public string Describe() => Code switch
    {
        0 => "成功",
        1 => "用户在系统授权窗口里取消了",
        _ => "门户返回失败（" + Code + "）",
    };
}
