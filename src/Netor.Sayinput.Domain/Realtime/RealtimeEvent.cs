namespace Netor.Sayinput.Domain.Realtime;

/// <summary>
/// 实时会话下行事件基类：Provider 推送给主程序的事件统一继承本类型。
/// 具体事件（音频、转写、工具调用等）定义在各自独立文件中，按类型分发处理。
/// </summary>
/// <param name="SessionId">会话代次凭据；会话失效后收到的事件应被丢弃。</param>
public abstract record RealtimeEvent(string SessionId);