using Netor.Sayinput.Domain.Abstractions;
using Netor.Sayinput.Domain.Models;
using Netor.Sayinput.Infrastructure.Platform.Injection;
using Netor.Sayinput.Infrastructure.Platform.Input.Portal;

namespace Netor.Sayinput.Infrastructure.Tests;

/// <summary>
/// Wayland 门户注入的决策逻辑。核心约束不是「能不能按键」，而是三条：
/// <list type="number">
/// <item>用户拒绝授权后不得每次发送都重新弹窗，那等于把一次拒绝变成持续骚扰；</item>
/// <item>「门户不存在」与「用户拒绝」必须给出不同结果，前者让用户去授权是白点；</item>
/// <item>会话中途失效要能自愈，不能一次断连就永久失效。</item>
/// </list>
/// </summary>
[TestClass]
public sealed class WaylandTextInjectorTests
{
    private static readonly ClipboardWriteReceipt Receipt = new("receipt-1", null, false);

    private static InjectOptions Options => new();

    [TestMethod]
    public async Task 授权成功后派发粘贴()
    {
        var session = new FakePortalSession();
        var injector = new WaylandTextInjector(() => session);

        var result = await injector.InjectAsync("文本", Receipt, Options, CancellationToken.None);

        Assert.AreEqual(InjectOutcome.Succeeded, result.Outcome);
        Assert.AreEqual(InjectDeliveryState.PasteShortcutDispatched, result.Delivery);
        Assert.AreEqual(1, session.OpenCount);
        Assert.AreEqual(1, session.Chords.Count);
        Assert.AreEqual((X11KeySender.ControlLeft, X11KeySender.V), session.Chords[0]);
    }

    [TestMethod]
    public async Task 会话复用不重复授权()
    {
        var session = new FakePortalSession();
        var injector = new WaylandTextInjector(() => session);

        await injector.InjectAsync("一", Receipt, Options, CancellationToken.None);
        await injector.InjectAsync("二", Receipt, Options, CancellationToken.None);
        await injector.InjectAsync("三", Receipt, Options, CancellationToken.None);

        Assert.AreEqual(1, session.OpenCount, "已建立的会话应重复使用，不能每次都弹授权窗");
        Assert.AreEqual(3, session.Chords.Count);
    }

    [TestMethod]
    public async Task 用户拒绝后短期内不再弹窗()
    {
        var session = new FakePortalSession
        {
            FailOnOpen = new PortalUnavailableException(
                PortalFailureKind.PermissionRequired, "远程输入授权被取消。"),
        };
        var clock = new FakeTime(DateTimeOffset.UnixEpoch);
        var injector = new WaylandTextInjector(() => session, clock);

        var first = await injector.InjectAsync("一", Receipt, Options, CancellationToken.None);
        Assert.AreEqual(InjectOutcome.PortalPermissionRequired, first.Outcome);

        for (var i = 0; i < 5; i++)
        {
            var next = await injector.InjectAsync("再次", Receipt, Options, CancellationToken.None);
            Assert.AreEqual(InjectOutcome.PortalPermissionRequired, next.Outcome);
        }

        Assert.AreEqual(1, session.OpenCount, "拒绝后的冷却期内不得反复弹授权窗");

        clock.Advance(TimeSpan.FromMinutes(11));
        var retry = await injector.InjectAsync("冷却后", Receipt, Options, CancellationToken.None);
        Assert.AreEqual(InjectOutcome.PortalPermissionRequired, retry.Outcome);
        Assert.AreEqual(2, session.OpenCount, "冷却结束后应重新尝试授权");
    }

    /// <summary>
    /// 回归：门户不存在曾与「用户拒绝」共用同一个结果，界面于是提示「去系统弹窗里允许」，
    /// 而用户根本没有弹窗可点。这是环境缺陷，必须报成发送失败并给出安装指引。
    /// </summary>
    [TestMethod]
    public async Task 门户不存在时报发送失败而非要求授权()
    {
        var session = new FakePortalSession
        {
            FailOnOpen = new PortalUnavailableException(
                PortalFailureKind.Unsupported, "没有找到 xdg-desktop-portal。"),
        };
        var injector = new WaylandTextInjector(() => session);

        var result = await injector.InjectAsync("x", Receipt, Options, CancellationToken.None);

        Assert.AreEqual(InjectOutcome.SendInputFailed, result.Outcome);
        StringAssert.Contains(result.Detail, "portal");
    }

    [TestMethod]
    public async Task 门户不存在时也不反复探测()
    {
        var session = new FakePortalSession
        {
            FailOnOpen = new PortalUnavailableException(
                PortalFailureKind.Unsupported, "没有找到 xdg-desktop-portal。"),
        };
        var clock = new FakeTime(DateTimeOffset.UnixEpoch);
        var injector = new WaylandTextInjector(() => session, clock);

        await injector.InjectAsync("一", Receipt, Options, CancellationToken.None);
        await injector.InjectAsync("二", Receipt, Options, CancellationToken.None);

        Assert.AreEqual(1, session.OpenCount, "环境缺陷在冷却期内不应重复探测");
    }

    [TestMethod]
    public async Task 会话失效后重新建立()
    {
        var session = new FakePortalSession();
        var injector = new WaylandTextInjector(() => session);

        await injector.InjectAsync("一", Receipt, Options, CancellationToken.None);
        Assert.AreEqual(1, session.OpenCount);

        // 门户重启或用户撤销共享：会话在发送时报错，应被关闭。
        session.FailNextChord = "连接已断开";
        var broken = await injector.InjectAsync("二", Receipt, Options, CancellationToken.None);
        Assert.AreEqual(InjectOutcome.SendInputFailed, broken.Outcome);
        Assert.IsFalse(session.IsOpen);

        var recovered = await injector.InjectAsync("三", Receipt, Options, CancellationToken.None);
        Assert.AreEqual(InjectOutcome.Succeeded, recovered.Outcome);
        Assert.AreEqual(2, session.OpenCount);
    }

    [TestMethod]
    public async Task 重置授权后允许重新弹窗()
    {
        var session = new FakePortalSession
        {
            FailOnOpen = new PortalUnavailableException(
                PortalFailureKind.PermissionRequired, "远程输入授权被取消。"),
        };
        var clock = new FakeTime(DateTimeOffset.UnixEpoch);
        var injector = new WaylandTextInjector(() => session, clock);

        await injector.InjectAsync("一", Receipt, Options, CancellationToken.None);
        Assert.AreEqual(1, session.OpenCount);

        injector.ResetAuthorization();
        session.FailOnOpen = null;
        var result = await injector.InjectAsync("二", Receipt, Options, CancellationToken.None);

        Assert.AreEqual(InjectOutcome.Succeeded, result.Outcome);
        Assert.AreEqual(2, session.OpenCount, "重置后应允许再次请求授权");
    }

    private sealed class FakePortalSession : IPortalKeyboardSession
    {
        private bool _open;

        public PortalUnavailableException? FailOnOpen { get; set; }

        public string? FailNextChord { get; set; }

        public int OpenCount { get; private set; }

        public List<(uint Modifier, uint Key)> Chords { get; } = [];

        public List<uint> Taps { get; } = [];

        public bool IsOpen => _open;

        public void Open(TimeSpan authorizationTimeout)
        {
            OpenCount++;
            if (FailOnOpen is { } error)
            {
                throw error;
            }

            _open = true;
        }

        public void TapChord(uint modifierKeysym, uint keysym)
        {
            if (FailNextChord is { } reason)
            {
                FailNextChord = null;
                _open = false;
                throw new PortalUnavailableException(PortalFailureKind.Unavailable, reason);
            }

            Chords.Add((modifierKeysym, keysym));
        }

        public void TapKeysym(uint keysym) => Taps.Add(keysym);

        public void PressKeysym(uint keysym, bool pressed)
        {
        }

        public void Dispose() => _open = false;
    }

    private sealed class FakeTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }
}
