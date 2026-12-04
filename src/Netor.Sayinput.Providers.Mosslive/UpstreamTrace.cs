namespace Netor.Sayinput.Providers.Mosslive;

/// <summary>
/// 上游报文追踪开关（<c>SAYINPUT_MOSS_TRACE=1</c>）。默认关闭：正常运行时 stdout/stderr 只记帧与错误，
/// 开启后把上行 JSON 与下行事件原文写入 stderr，用于定位服务端「invalid control event」这类无上下文报错。
/// **不含 API Key**：密钥只出现在握手请求头，不进入报文。
/// </summary>
internal static class UpstreamTrace
{
    public static bool Enabled { get; } = Read();

    private static bool Read()
    {
        var value = Environment.GetEnvironmentVariable("SAYINPUT_MOSS_TRACE");
        return value is not null && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));
    }
}
