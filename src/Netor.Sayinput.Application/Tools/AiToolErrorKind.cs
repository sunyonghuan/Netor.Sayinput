namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// AI 工具错误类别：区分调度层校验失败与处理器执行失败。
/// 超时、取消、会话门控类别由调度器（<see cref="AiToolDispatcher"/>）使用；
/// 去重不产生新类别，重复调用回送首次结果。
/// </summary>
public enum AiToolErrorKind
{
    /// <summary>注册表中无此名称的工具。</summary>
    UnknownTool,

    /// <summary>参数缺失、类型错、越界、非枚举值或含未知字段，未进入处理器。</summary>
    InvalidArguments,

    /// <summary>处理器执行时抛异常或返回失败。</summary>
    ExecutionFailed,

    /// <summary>调用绑定的会话已过期或无活动会话，未执行。</summary>
    StaleSession,

    /// <summary>执行超过配置的超时上限；不自动重试。</summary>
    TimedOut,

    /// <summary>调用被取消。</summary>
    Cancelled,
}