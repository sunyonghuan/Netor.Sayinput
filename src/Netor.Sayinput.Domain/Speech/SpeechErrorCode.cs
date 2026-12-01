namespace Netor.Sayinput.Domain.Speech;

/// <summary>
/// <c>Failed</c> 帧的错误码（03 §5.7）。码值与语义一一对应，不得复用。
/// </summary>
public static class SpeechErrorCode
{
    public const int ProviderConnectFailed = 1001;
    public const int ProviderAuthFailed = 1002;
    public const int UpstreamClosed = 1003;
    public const int UpstreamTimeout = 1004;
    public const int ProtocolVersionMismatch = 1005;
    public const int AudioFormatUnsupported = 1006;
    public const int ProviderInternal = 1007;
    public const int ProtocolPartialSemantics = 1008;
    public const int ProviderConfigInvalid = 1009;

    /// <summary>该错误码之后是否允许用户直接重试。</summary>
    public static bool IsRecoverable(int code) => code
        is ProviderConnectFailed or UpstreamClosed or UpstreamTimeout;

    /// <summary>面向用户的中文说明。主进程只展示，不参与逻辑判断。</summary>
    public static string Describe(int code) => code switch
    {
        ProviderConnectFailed => "无法连接到供应商服务",
        ProviderAuthFailed => "供应商鉴权失败，请检查密钥",
        UpstreamClosed => "供应商在会话中关闭了连接",
        UpstreamTimeout => "供应商响应超时",
        ProtocolVersionMismatch => "供应商协议版本不匹配",
        AudioFormatUnsupported => "供应商不接受当前音频格式",
        ProviderInternal => "供应商适配进程内部错误",
        ProtocolPartialSemantics => "增量文本序号异常",
        ProviderConfigInvalid => "供应商配置无效",
        _ => "未知错误",
    };
}

/// <summary><c>Closed</c> 帧的 <c>reason</c> 取值（03 §5.8）。</summary>
public static class SpeechCloseReason
{
    public const string Completed = "completed";
    public const string Aborted = "aborted";
    public const string Failed = "failed";
    public const string Timeout = "timeout";
}

/// <summary><c>ProcessState</c> 帧的 <c>state</c> 取值（03 §5.1）。</summary>
public static class SpeechProcessStateKind
{
    public const string Warming = "warming";
    public const string Ready = "ready";
    public const string Unavailable = "unavailable";
}
