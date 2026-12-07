# DPI 与窗口行为

> 目标：三平台五种 RID 下界面不糊、不偏移、不抢焦点。逻辑像素与物理像素必须分清。

## 1. 像素单位

| 场景 | 单位 |
| --- | --- |
| XAML 尺寸、`Margin`、`FontSize` | 逻辑像素（DIP） |
| 自绘 `Bounds` | 逻辑像素 |
| Win32 / X11 API、窗口位置 | 物理像素 |
| `CapsuleMetrics.WindowSide` | 逻辑像素，落位前乘 `RenderScaling` |

换算点只在窗口层（`OverlayGeometry`、`PanelGeometry`）做一次；控件内不乘缩放系数。

## 2. 悬浮窗口尺寸

```text
sidePx = round(CapsuleMetrics.For(ui.overlaySizePx).WindowSide × scaling)
```

- 必须由 `CapsuleMetrics` 计算，不手写。
- 首帧前 XAML 给一个合理初值（`Width=60`），避免 0×0 被裁。
- 窗口是正方形画布，比视觉本体大一圈，用于容纳光晕与柔光。

## 3. 位置计算

| 项 | 规则 |
| --- | --- |
| 默认位置 | 主屏工作区水平居中、距底 24 逻辑像素 |
| 记忆 | 存「水平偏移 + 距底距离」（`ui.overlayOffset`，`0,24`） |
| 吸附 | 距边 < 12 时吸到 12 |
| 多显示器 | 跟随鼠标所在显示器的工作区 |
| 分辨率变化 | 偏移不变，按新工作区重新居中 |
| 锚点扣除 | `CapsuleMetrics.AnchorInset` 必须从距底距离里扣掉，否则窗口变大时胶囊离线更远 |

## 4. 窗口属性

| 属性 | 悬浮层 | 主窗口 |
| --- | --- | --- |
| `WindowDecorations` | `None` | 默认 |
| `Background` | `Transparent` | `{Binding Chrome.PageBrush}` |
| `TransparencyLevelHint` | `Transparent` | — |
| `ShowActivated` | `False` | 默认 |
| `Topmost` | `True` | `False` |
| `ShowInTaskbar` | `False` | `True` |
| `CanResize` | `False` | `True`（有 `MinWidth/MinHeight`） |

Win32 侧还需 `WS_EX_NOACTIVATE` + `WS_EX_TOOLWINDOW`；Linux 侧 X11 装饰策略见 `X11DecorationPolicy`。

## 5. 标题

| 窗口 | 标题常量 |
| --- | --- |
| 主窗口 | `WindowTitles.Main` |
| 悬浮胶囊 | `WindowTitles.Overlay` |
| 面板 | `WindowTitles.Panel` |
| 确认框 | `WindowTitles.Confirm` |
| 运行环境提示 | `WindowTitles.RuntimeNotice` |
| 首启引导 | `WindowTitles.FirstRun` |

所有标题必须以 `Sayinput` 开头，由 `AppIdentityTests` 自动断言。XAML 只引用常量。

## 6. 层级与置顶

- 悬浮层与面板 `Topmost=True`，但出现模态对话框时必须先收起面板，避免两个 Topmost 窗口互相压。
- 首启浮层写在主窗口内，不新开窗口。
- `TopmostKeeper` 负责在系统抢置顶后恢复，不要在业务代码里反复设 `Topmost`。

## 7. Linux 特殊处理

| 项 | 规则 |
| --- | --- |
| X11 装饰 | 无边框窗口需自己处理装饰策略，见 `X11DecorationPolicy` |
| 工作区 | `X11Workspace` 负责跟随工作区切换 |
| Wayland | 不允许直接操作窗口位置时，退化为默认居中并记录日志 |
| 输入法 | 悬浮层不抢焦点，避免打断输入法候选 |

## 8. 禁止项

- 禁止在控件里读 `RenderScaling` 做尺寸换算。
- 禁止手写窗口尺寸而不来自 `CapsuleMetrics` / `PanelGeometry`。
- 禁止在 XAML 写死窗口位置（`Position`）。
- 禁止用 `Screen.Primary` 代替「鼠标所在屏幕」。
- 禁止在 macOS / Linux 上假设 Win32 行为（如 `WS_EX_NOACTIVATE`）。

## 9. 相关代码

`Shell/CapsuleMetrics.cs`、`Shell/OverlayGeometry.cs`、`Shell/OverlayPlacement.cs`、`Shell/PanelGeometry.cs`、`Shell/X11Workspace.cs`、`Shell/TopmostKeeper.cs`。
