namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具执行结果：成功时 <paramref name="Error"/> 与 <paramref name="ErrorKind"/> 为 null；
/// 失败时 <paramref name="ResultJson"/> 为 null。
/// </summary>
/// <param name="Success">是否执行成功。</param>
/// <param name="ResultJson">成功时的结果 JSON 文本；失败时为 null。</param>
/// <param name="Error">失败时的错误说明；成功时为 null。</param>
/// <param name="ErrorKind">失败时的错误类别；成功时为 null。</param>
public sealed record AiToolResult(
    bool Success,
    string? ResultJson,
    string? Error,
    AiToolErrorKind? ErrorKind)
{
    /// <summary>构造成功结果。</summary>
    /// <param name="resultJson">结果 JSON 文本。</param>
    public static AiToolResult Ok(string resultJson) => new(true, resultJson, null, null);

    /// <summary>构造失败结果。</summary>
    /// <param name="kind">错误类别。</param>
    /// <param name="error">错误说明。</param>
    public static AiToolResult Fail(AiToolErrorKind kind, string error) => new(false, null, error, kind);
}