namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 实时会话宿主的创建门面：Application 只依赖本接口得到 <see cref="IRealtimeConversationSession"/>，
/// 不接触 Infrastructure 的进程宿主具体类型；实现在 CompositionRoot 注册。
/// </summary>
public interface IRealtimeConversationSessionFactory
{
    /// <summary>
    /// 创建一个尚未启动的实时会话宿主。调用方不得重复创建同一 <paramref name="sessionId"/>。
    /// </summary>
    /// <param name="sessionId">32 位小写十六进制会话标识。</param>
    /// <param name="providerId">speechs/ 下的供应商标识。</param>
    /// <returns>未调用 <c>StartAsync</c> 的会话实例。</returns>
    IRealtimeConversationSession Create(string sessionId, string providerId);
}
