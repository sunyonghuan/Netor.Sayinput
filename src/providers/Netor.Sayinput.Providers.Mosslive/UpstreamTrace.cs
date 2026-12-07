namespace Netor.Sayinput.Providers.Mosslive;

/// <summary>
/// 上游报文追踪开关。默认关闭：正常运行时 stdout/stderr 只记帧与错误，
/// 开启后把上行 JSON 与下行事件原文写入 stderr，用于定位「invalid control event」这类无上下文报错。
/// <para>
/// 配置优先、环境变量兜底：设置页的开关写进 <c>traceUpstream</c> 字段，
/// 已部署或远程排障仍可用 <c>SAYINPUT_MOSS_TRACE=1</c> 覆盖，
/// 避免为了看一眼报文就必须改用户配置。
/// </para>
/// <para>
/// <b>不含 API Key</b>：密钥只出现在握手请求头，不进入报文。
/// </para>
/// </summary>
internal static class UpstreamTrace
{
    private static int _fromConfig;

    /// <summary>配置里打开追踪时为 true。进程启动时由 <see cref="Apply"/> 写入。</summary>
    public static bool Enabled => Volatile.Read(ref _fromConfig) == 1 || FromEnvironment();

    /// <summary>把配置里的开关应用到本次进程生命周期。</summary>
    public static void Apply(bool enabled) => Volatile.Write(ref _fromConfig, enabled ? 1 : 0);

    private static bool FromEnvironment()
    {
        var value = Environment.GetEnvironmentVariable("SAYINPUT_MOSS_TRACE");
        return value is not null && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));
    }
}
