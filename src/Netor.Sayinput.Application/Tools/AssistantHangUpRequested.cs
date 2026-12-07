namespace Netor.Sayinput.Application.Tools;

/// <summary>
/// hang_up 工具触发的不可变结束信号：供助理会话编排器 / 状态机消费（步骤 4）。
/// 工具本身不关闭会话，会话关闭与设备停止由编排器消费本信号后执行。
/// </summary>
/// <param name="SessionId">触发挂断的实时会话标识。</param>
/// <param name="ResponseId">触发挂断的模型响应标识。</param>
/// <param name="CallId">触发挂断的工具调用标识。</param>
public sealed record AssistantHangUpRequested(string SessionId, string ResponseId, string CallId);