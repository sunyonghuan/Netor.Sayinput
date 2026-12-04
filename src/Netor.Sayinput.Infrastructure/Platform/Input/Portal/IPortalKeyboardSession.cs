namespace Netor.Sayinput.Infrastructure.Platform.Input.Portal;

/// <summary>
/// 合成键盘事件的抽象。真实实现走 xdg-desktop-portal 的 RemoteDesktop，
/// 单元测试用假实现验证「门户拒绝后不反复弹授权窗」这类决策。
/// </summary>
internal interface IPortalKeyboardSession : IDisposable
{
    bool IsOpen { get; }

    /// <summary>建立会话并等待授权；用户拒绝或门户缺失时抛异常。</summary>
    void Open(TimeSpan authorizationTimeout);

    void TapChord(uint modifierKeysym, uint keysym);

    void TapKeysym(uint keysym);

    void PressKeysym(uint keysym, bool pressed);
}
