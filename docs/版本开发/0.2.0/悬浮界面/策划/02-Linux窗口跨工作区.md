# Linux 窗口跨工作区

## 1. 现象

在 Linux 上，胶囊与面板只出现在程序启动时所在的那个虚拟桌面；切到别的桌面，两个窗口都消失，
热键与语音唤醒仍然工作，但用户看不到任何反馈。

**先澄清一个易混淆点：**这里说的是**虚拟桌面（workspace）**，不是接了两台物理显示器。
Cinnamon 上切换方式是 `Ctrl+Alt+方向键`，或触控板三指左右滑动（触控板手势走的是同一个
muffin 动作，只是多了一段水平滑动动画）。物理多显示器不需要任何额外处理——窗口本来就是
覆盖整个屏幕坐标空间的；虚拟桌面则是合成器按桌面号过滤窗口，必须显式声明才能跨过去。

Windows 与 macOS 没有这个问题（单桌面模型 / 全局浮动层语义），只有 Linux 的虚拟桌面需要显式声明。

## 2. 现状

两个悬浮窗都是普通 Avalonia `Window`，平台特化只有一处 `WindowChrome.ApplyFloating`，而它的第一行是：

```csharp
if (!OperatingSystem.IsWindows())
{
    return;
}
```

即 Linux 分支是空的。除 `X11DecorationPolicy`（只管窗口装饰由谁画）外，仓库里没有任何工作区相关代码。

窗口当前的可见性相关属性只有：`Topmost = true`、`ShowInTaskbar = false`、`WindowDecorations = None`。
`Topmost` 只保证叠在其他窗口之上，**不保证跨工作区**——切走工作区时整个桌面都不在合成里。

## 3. 方案演进（两次修正）

| 版本 | 做法 | 结论 |
|---|---|---|
| v1 | `Opened` 里 `XChangeProperty` 写 `_NET_WM_DESKTOP = 0xFFFFFFFF` | **无效**。窗口管理器只在接管窗口时读一次属性，早于 `Opened` |
| v2 | 向根窗口发 `_NET_WM_DESKTOP` + `_NET_WM_STATE_STICKY` 两条 ClientMessage | **muffin 不接受粘性**（见 3.2 实测） |
| v3（当前） | 发粘性请求 + **跟随当前桌面**，搬运窗口的具体桌面号 | **muffin 上生效，已验证** |

### 3.1 v1 的错误：把属性写入当成生效

第一版在 `Opened` 里 `XChangeProperty`，用 `xprop` 读到 `4294967295` 就判定生效——**这是一次误判**：
`xprop` 读的是客户端自己写进去的字节，窗口管理器从头到尾没理会。实机切桌面窗口照样消失。

根因是时序：窗口管理器只在「接管（manage）窗口」那一刻读一次 `_NET_WM_DESKTOP`，
而接管发生在窗口第一次 map 时，早于 Avalonia 的 `Opened`。

### 3.2 v2 的错误：muffin 根本不做粘性

v2 改发 ClientMessage（与 `xdotool set_desktop_for_window` 同一条路），编码层面已核对无误
（结构补齐到 192 字节、常量、掩码、字段偏移都有单测锁定）。真机结果：

```
_NET_WM_DESKTOP(CARDINAL) = 2                                  ← 还是原桌面号
_NET_WM_STATE(ATOM) = _NET_WM_STATE_SKIP_TASKBAR, _NET_WM_STATE_ABOVE,
                      _NET_WM_STATE_STICKY                     ← 标记被记下，但没生效
```

桌面号那条被丢弃，状态位那条只被记成一个 tag。对照同机 `plank` 停靠栏，真正跨桌面的窗口是：

```
_NET_WM_DESKTOP(CARDINAL) = 4294967295
_NET_WM_STATE(ATOM) = _NET_WM_STATE_SKIP_PAGER, _NET_WM_STATE_SKIP_TASKBAR, _NET_WM_STATE_STICKY
```

两种值必须同时成立，而我们的桌面号始终改不过去。为排除「我们发错了」，用三种独立工具各试一次：

| 手段 | 结果 |
|---|---|
| `xdotool set_desktop_for_window <xid> 0`（具体桌面号） | **立即生效**，属性变 `0` |
| `xdotool set_desktop_for_window <xid> -1`（粘性） | 无效，属性仍 `0` |
| `wmctrl -i -r <xid> -b add,sticky` | 无效，属性仍 `2` |
| 先 `xprop -set _NET_WM_DESKTOP 4294967295` 再 unmap/map | 被改写回 `2` |
| 先 `xprop -set _NET_WM_STATE <STICKY>` 再 unmap/map | 被改写回原状态 |

结论：**muffin 不采纳任何运行期粘性请求，只接受具体桌面号。**这不是我们编码的问题，
所以「如实标注为不支持」在这里等于功能不可用，必须换路。

### 3.3 v3：跟随当前桌面

muffin 接受具体桌面号，那就自己跟：

```
每 400 ms（DispatcherTimer，UI 线程）：
    current = 读根窗口 _NET_CURRENT_DESKTOP
    for 每个已登记窗口:
        own = 读该窗口 _NET_WM_DESKTOP
        读不到     → 失败计数 +1，连续 3 次就注销窗口（已销毁的 XID 会一直 BadWindow）
        own == 0xFFFFFFFF 或 own == current → 跳过（粘性已被采纳，不能再用具体号覆盖）
        否则       → 发 _NET_WM_DESKTOP = current 的 ClientMessage
```

要点：

- **先发粘性请求，再跟随。**支持粘性的窗口管理器（KDE / XFCE）会直接采纳，跟随逻辑读到
  `0xFFFFFFFF` 自动跳过；不支持的就走搬家。两条路径共存不打架。
- **每次都重读归属，不缓存。**粘性请求是异步的，窗口管理器可能稍后才采纳。现读现判，
  就不需要预设「多久之后算采纳」这种脆弱的时间假设。
- **同一条 X 连接、同一个线程。**`XSendEvent` 在 UI 线程发出，避免引入 `XInitThreads`。
  每次只读一个只读属性，代价可忽略。
- **`Bind` 不需要。**搬迁只发消息，不改属性，不需要窗口管理器回执。
- **`Detach` 在 `Closed` 时调用**，把窗口从跟随表摘掉。
- **切换瞬间的观感：**搬运发生在切桌面后一个轮询周期内（≤400 ms）。用户在动画期间看不到窗口，
  动画结束后窗口已在当前桌面。这比 v2 预期的「始终可见」差一档，但比「完全消失」好。

### 3.4 为什么不用事件监听

监听 `_NET_CURRENT_DESKTOP` 的 `PropertyNotify` 需要：另一条 X 连接 + 独立线程 + 事件循环 +
`XInitThreads` 的线程安全约束。而这里每次只需读一个只读属性，且必须顺带在 UI 线程发搬迁消息。
400 ms 轮询在切换桌面这种人工操作上完全够用，复杂度低一个数量级。

### 3.5 开关

沿用仓库已有的环境变量约定（对照 `SAYINPUT_X11_CSD`），`SAYINPUT_X11_WORKSPACE`：

| 取值 | 模式 | 行为 |
|---|---|---|
| 未设置 / 其它 | `Follow` | 发粘性请求 + 跟随当前桌面 |
| `0` / `false` / `off` / `none` | `Off` | 完全不干预，回到旧行为 |
| `sticky` | `Sticky` | 只发粘性请求，不搬窗口（给确认支持粘性的 WM） |

默认 `Follow`：muffin 上只有搬家有效，默认必须是能用的那个。

### 3.6 失败处理

`XOpenDisplay` 返回 0、`libX11.so.6` 缺失、`EntryPointNotFoundException`、XID 为 0 —— 全部**静默跳过**，
不抛异常、不写用户可见错误、不阻塞窗口显示。理由：跨工作区只是体验增强，不是功能前置条件；
在 Wayland、headless、容器里缺少 X11 库都是正常情况。

跟随侧另外两条：常驻连接打不开就整条路放弃（重试不会成功，只会刷屏）；
单个窗口连续 3 次读不到就注销（窗口销毁后 `BadWindow` 会一直失败）。

### 3.7 如何确认真的生效（不要再用 `xprop` 单独下结论）

`xprop` 只能看到属性的字节，看不到窗口管理器有没有采纳——v1 就是栽在这里。

| 手段 | 能证明什么 | 不能证明什么 |
|---|---|---|
| `xprop -id <xid> _NET_WM_DESKTOP` | 属性当前值 | 值是不是窗口管理器采纳的结果 |
| `xdotool get_desktop_for_window` | 窗口管理器报告的归属 | 窗口有没有真的画出来 |
| 切桌面后**截图比对窗口区域像素** | 窗口确实在该桌面被合成出来 | — |

第三行才是验收。v3 用 4 个桌面各截一张，比对胶囊/面板矩形区域内的 accent 像素数：
若窗口消失，该区域只剩壁纸，青绿像素会归零。

## 4. Wayland：明确不支持

Wayland 协议里没有「窗口属于所有工作区」的概念：`xdg_toplevel` 不暴露工作区模型，
合成器也不提供客户端可调用的接口。`wlr-layer-shell` 只被部分合成器支持（sway、river 等），
且它解决的是「layer 平面」而不是「虚拟桌面」，Avalonia 也不原生支持。

XWayland 下窗口是 X11 窗口，但进入合成器的是 `xdg_toplevel`，EWMH 的桌面归合成器自己管——**不保证生效**。

因此 Wayland 下**不做任何伪装调用**，如实记录为已知限制，给出用户可操作的手动路径
（KDE 的「窗口规则 → 所有桌面」、GNOME 的扩展）。

## 5. 影响面

| 文件 | 改动 |
|---|---|
| `Shell/X11WorkspacePolicy.cs` | 三态解析（Follow / Sticky / Off），纯函数可单测 |
| `Shell/X11Workspace.cs` | libX11 互操作：`XSendEvent` 发消息、`XGetWindowProperty` 读属性 |
| `Shell/X11Workspace.Follow.cs` | 跟随逻辑：轮询、登记/注销、失败计数 |
| `Views/OverlayWindow.axaml.cs` | `Opened` 调用 `Apply`，`Closed` 调用 `Detach` |
| `Views/PanelWindow.axaml.cs` | 同上 |
| `tests/.../X11WorkspacePolicyTests.cs` | 三态解析与三个判定函数 |
| `tests/.../X11WorkspaceTests.cs` | 互操作布局：结构长度、字段偏移、常量 |

为了让测试能核对互操作布局，`Netor.Sayinput.Desktop.csproj` 加了
`InternalsVisibleTo = Netor.Sayinput.Desktop.Tests`（与 Application / Infrastructure 同一做法）。

不涉及 Native AOT 风险：只用 `LibraryImport`（源生成），无反射、无动态代码。

## 6. 验收标准

1. `Resolve` 对 `null` / 空 / 认不出的值返回 `Follow`，对 `sticky` 返回 `Sticky`，对 `0` / `false` / `off` / `none` 返回 `Off`。
2. `AllDesktops` 等于 `0xFFFFFFFF`。
3. `XClientMessageEvent` 的 `Marshal.SizeOf` 等于 `XEvent`（64 位 192 字节），关键字段偏移与 Xlib 一致。
4. 非 Linux 平台上调用 `Apply` 不产生任何 P/Invoke（不加载 libX11）。
5. Linux X11 真机：切到其它工作区后胶囊与面板仍可见（`Ctrl+Alt+方向键` 与三指滑动各一次），切回后位置不变。

## 7. 未覆盖

- 条目 5 的三指滑动路径未单独验证（与键盘切换走同一个 muffin 动作，风险低）。
- i3 / sway 等平铺窗口管理器未验证：前者预期走 Sticky 且可能有效，后者预期不支持（Wayland）。
- 切桌面瞬间到下一个轮询周期之间（≤400 ms）窗口不在当前桌面，动画期间不可见。
