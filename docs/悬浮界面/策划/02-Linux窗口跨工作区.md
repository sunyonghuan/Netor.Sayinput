# Linux 窗口跨工作区

## 1. 现象

在 Linux 上，胶囊与面板只出现在程序启动时所在的那个虚拟桌面；切到别的工作区，两个窗口都消失，
热键与语音唤醒仍然工作，但用户看不到任何反馈。

Windows 与 macOS 没有这个问题（单桌面模型 / 全局浮动层语义），只有 Linux 的虚拟桌面需要显式声明。

## 2. 现状

两个悬浮窗都是普通 Avalonia `Window`，平台特化只有一处 `WindowChrome.ApplyFloating`，而它的第一行是：

```csharp
if (!OperatingSystem.IsWindows())
{
    return;
}
```

即 Linux 分支是空的。除 `X11DecorationPolicy`（只管窗口装饰由谁画）外，仓库里没有任何工作区相关代码，
`src/` 全局检索 `Workspace` 无实现。

窗口当前的可见性相关属性只有：`Topmost = true`、`ShowInTaskbar = false`、`WindowDecorations = None`。
`Topmost` 只保证叠在其他窗口之上，**不保证跨工作区**——切走工作区时整个桌面都不在合成里。

## 3. 方案

### 3.1 X11：把窗口标成「所有桌面」

EWMH（`_NET_WM_DESKTOP`）约定 `0xFFFFFFFF` 表示该窗口出现在所有桌面。
这是 X11 下唯一标准且被主流窗口管理器支持的做法（KDE、XFCE、Cinnamon、MATE、Openbox、Mutter on Xorg）。

实现方式：`libX11` P/Invoke，与仓库既有 `X11KeySender`、`LinuxScreenText.X11` 风格一致，
不依赖 `xprop`、`wmctrl` 等外部命令。

```
XOpenDisplay(NULL)
atom = XInternAtom(display, "_NET_WM_DESKTOP", False)
XChangeProperty(display, xid, atom, XA_CARDINAL /* 6 */, 32, PropModeReplace /* 0 */, &0xFFFFFFFF, 1)
XFlush(display)
XCloseDisplay(display)
```

要点：

- **写 `_NET_WM_DESKTOP` 属性，不发 `_NET_WM_STATE` 消息。**
  EWMH 里 `_NET_WM_DESKTOP` 允许客户端为自己设置，窗口管理器读取后接管；
  而 `_NET_WM_STATE` 是窗口管理器维护的属性，客户端必须发 ClientMessage 请求，直接写属性会被覆盖。
  用前者只需要一次属性写入，代码量与失败面都小得多。
- **窗口 XID 取 `window.TryGetPlatformHandle()?.Handle`。** 这在 Windows 上返回 `HWND`，
  在 X11 上返回 X 窗口 ID，都是同一个 API，不需要额外分支。
- **在窗口 `Opened` 之后应用。** 此时窗口已 map，属性写入会被窗口管理器立即采纳。
  代价是启动瞬间窗口先出现在当前桌面再跳成「所有桌面」，可能有一帧闪烁。
- **format 32 的数据按 `long` 传。** Xlib 规定 format 32 的元素类型是 `long`，
  64 位平台必须传 8 字节元素，只写 4 字节会把相邻内存当数据读。

### 3.2 不做 follow 模式（用户确认）

原本考虑的兜底是「轮询 `_NET_CURRENT_DESKTOP`，桌面变化时把窗口搬过去」。**本轮不实现**，理由：

- 切换瞬间窗口仍会短暂消失再出现，观感比 sticky 差；
- 引入一个常驻轮询，与「单一时间源、少计时器」的既有约束冲突；
- 绝大多数桌面环境认 `_NET_WM_DESKTOP = 0xFFFFFFFF`，兜底解决的是少数窗口管理器（如 i3 的 tabbed 布局）。

因此在不支持的窗口管理器上，本功能如实标注为「不支持」，不做伪实现。

### 3.3 开关

沿用仓库已有的环境变量约定（对照 `SAYINPUT_X11_CSD`），新增 `SAYINPUT_X11_WORKSPACE`：

| 取值 | 行为 |
|---|---|
| 未设置 / 其它 | `Sticky`：写入「所有桌面」 |
| `0` / `false` / `off` | `Off`：完全不干预，回到当前行为 |

默认 `Sticky`：这是绝大多数用户想要的行为，且失败时静默、不影响主流程。

### 3.4 失败处理

`XOpenDisplay` 返回 0、`libX11.so.6` 缺失、`EntryPointNotFoundException`、XID 为 0 —— 全部**静默跳过**，
不抛异常、不写用户可见错误、不阻塞窗口显示。理由：跨工作区只是体验增强，不是功能前置条件；
在 Wayland、headless、容器里缺少 X11 库都是正常情况。

异常不写入日志明文，只记一次类别（避免每窗口每次启动刷屏）。

## 4. Wayland：明确不支持

Wayland 协议里没有「窗口属于所有工作区」的概念：`xdg_toplevel` 不暴露工作区模型，
合成器也不提供客户端可调用的接口。`wlr-layer-shell` 只被部分合成器支持（sway、river 等），
且它解决的是「layer 平面」而不是「虚拟桌面」，Avalonia 也不原生支持。

XWayland 下窗口是 X11 窗口，理论上属性可写，但合成器未必继承 EWMH 语义——**不保证生效**。

因此：

- Wayland 下**不做任何伪装调用**，不写一个看起来生效实则无效的属性设置；
- 如实记录为已知限制；
- 给出用户可自行操作的手动路径，例如 KDE 的「窗口规则 → 所有桌面」、GNOME 的扩展。

## 5. 影响面

| 文件 | 改动 |
|---|---|
| `Shell/X11WorkspacePolicy.cs` | 新增：环境变量解析（纯函数，可单测） |
| `Shell/X11Workspace.cs` | 新增：libX11 互操作，`Apply(Window)` |
| `Views/OverlayWindow.axaml.cs` | `Opened` 中调用 |
| `Views/PanelWindow.axaml.cs` | `Opened` 中调用 |
| `tests/.../X11WorkspacePolicyTests.cs` | 新增 |

不涉及 Native AOT 风险：只用 `LibraryImport`（源生成），无反射、无动态代码。

## 6. 验收标准

1. `X11WorkspacePolicy.Resolve` 对 `null` / 空 / `sticky` 返回 `Sticky`，对 `0` / `false` / `off` 返回 `Off`，大小写不敏感。
2. `X11Workspace.TargetDesktop` 等于 `0xFFFFFFFF`。
3. 非 Linux 平台上调用 `Apply` 不产生任何 P/Invoke（不加载 libX11）。
4. Linux X11 真机：程序启动后切到另一个工作区，胶囊与面板仍在；切回后位置不变。
5. Linux Wayland 真机：行为不变（不支持），不出现异常或崩溃。

## 7. 未覆盖

- 条目 4、5 需要 Linux 真机，本会话不具备。
- i3 / sway 等平铺窗口管理器上的表现未验证：前者预期不支持（如实标注），后者预期不支持（Wayland）。
