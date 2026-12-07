namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具错误类别：区分调度层校验失败与处理器执行失败。
/// 超时、取消、去重等类别属后续 3b，暂不在本枚举中定义。
/// </summary>
public enum AiToolErrorKind
{
    /// <summary>注册表中无此名称的工具。</summary>
    UnknownTool,

    /// <summary>参数缺失、类型错、越界、非枚举值或含未知字段，未进入处理器。</summary>
    InvalidArguments,

    /// <summary>处理器执行时抛异常或返回失败。</summary>
    ExecutionFailed,
}