namespace Netor.Sayinput.Domain.Logic;

/// <summary>安装进程在拉起新进程之后怎么收尾。</summary>
public enum UpdateHandoffAction
{
    Done,
    RelaunchPrevious,
    RollbackAndRelaunch,
    Wait,
}

/// <summary>安装失败拉起旧进程；新进程退出且没有健康标记则回滚后再拉起。</summary>
public static class UpdateHandoff
{
    public static UpdateHandoffAction Decide(bool applySucceeded, bool healthy, bool exitedEarly)
    {
        if (!applySucceeded)
        {
            return UpdateHandoffAction.RelaunchPrevious;
        }

        if (healthy)
        {
            return UpdateHandoffAction.Done;
        }

        return exitedEarly ? UpdateHandoffAction.RollbackAndRelaunch : UpdateHandoffAction.Wait;
    }
}
