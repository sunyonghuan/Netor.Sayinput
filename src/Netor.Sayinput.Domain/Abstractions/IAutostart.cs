using Netor.Sayinput.Domain.Models;

namespace Netor.Sayinput.Domain.Abstractions;

/// <summary>
/// 把配置里的开机自启同步到当前系统。实现在 Infrastructure，只允许组合根注册。
/// 失败返回原因，不抛出。
/// </summary>
public interface IAutostart
{
    AutostartApplyResult Apply(bool enabled);
}
