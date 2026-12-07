# XAML 结构规范

> 目标：所有 `.axaml` 结构一致，避免「同一个项目里三种写法」。单文件超长必须拆。

## 1. 根元素

| 类型 | 根元素 | 必须属性 |
| --- | --- | --- |
| 主窗口 | `arc:ArcWindow` | `Title="{x:Static shell:WindowTitles.X}"`、尺寸、`Background="{Binding Chrome.PageBrush}"` |
| 悬浮层窗口 | `Window` | `WindowDecorations="None"`、`TransparencyLevelHint="Transparent"`、`ShowActivated="False"`、`Topmost="True"`、`ShowInTaskbar="False"` |
| 页面 | `UserControl` | `x:Name` + `x:DataType` |
| 控件模板 | `FuncControlTemplate`（C#） | 不写 `.axaml` |

窗口标题必须来自 `Shell/WindowTitles.cs`，不散写中文字面量；架构测试 `AppIdentityTests` 会断言全部以 `Sayinput` 开头。

## 2. 必写声明

```xml
<UserControl xmlns="https://github.com/avaloniaui"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:arc="https://github.com/AIDotNet/TKCode.Arc"
             xmlns:controls="using:Netor.Sayinput.Desktop.Controls"
             xmlns:vm="using:Netor.Sayinput.Desktop.ViewModels"
             x:Class="Netor.Sayinput.Desktop.Views.SettingsBody"
             x:Name="SettingsRoot"
             x:DataType="vm:ShellViewModel">
```

规则：

- `x:DataType` 必写。缺了它，`{Binding}` 在编译期不检查，改名时静默失效。
- `DataTemplate` 内同样必写 `x:DataType`。
- `x:Name` 只在需要从代码后置访问时加；纯绑定页面不需要。
- `xmlns` 顺序固定：avalonia → x → arc → 本项目 using，便于 review。

## 3. 文件长度与拆分

| 门槛 | 动作 |
| --- | --- |
| 单个 `.axaml` > 400 行 | 必须拆分 |
| 单个 `.axaml` > 600 行 | 拆成「页面 + 每卡片一个子控件」 |
| 现状参考 | `SettingsBody.axaml` 已 593 行，属待拆；新增内容不得再加进去 |

拆分方式：

- 按页拆：`Views/SettingsBody.Input.axaml` 这类分页子控件，由 `SettingsBody` 用 `IsVisible` 组合。
- 按区块拆：一张复杂卡片抽成独立 `UserControl`，通过 `DataContext` 绑定父 ViewModel。
- 拆分后原文件只留 `<Panel>` + 若干 `<local:Xxx IsVisible="{Binding ShowXxx}" />`。

## 4. 布局层级

| 规则 | 说明 |
| --- | --- |
| 层级不超过 6 层 | 超过说明该抽控件 |
| 首选 `Grid` / `DockPanel` | 表达「占满 + 固定」 |
| `StackPanel` 只用于线性排列 | 嵌套超过 3 层的 `StackPanel` 改 `Grid` |
| 不用 `Canvas` 做常规布局 | 只在自绘或锚点场景用 |
| `Margin` 不用负值 | 需要重叠时用 `Panel` |

## 5. 注释

必须在以下位置写注释：

| 位置 | 内容 |
| --- | --- |
| 非常规写法 | 为什么不用主题默认（如手工走 `Secondary`） |
| 经验性数值 | 尺寸/留白的来源（原型值、投影范围） |
| 显隐联动 | 为什么两个 `IsVisible` 必须互斥 |
| 与原型对应 | 对应 `.acts` / `@keyframes pop` 这类 |

注释写「为什么」，不写「这是什么」。`<!-- 保存按钮 -->` 属于噪声。

## 6. 尺寸与颜色

- 颜色：只能绑定 `Chrome.*` / `Palette.*`；唯一例外是原型给定的渐变（如面板分隔条），必须在注释里写明原型出处。
- 尺寸：优先用本文档 01/04 的刻度；不写魔法数字，必要时在控件里给命名常量。
- 不写 `Style` 覆盖主题样式：需要统一外观时改自绘控件或改用项目控件。

## 7. 事件与代码后置

| 情况 | 做法 |
| --- | --- |
| 有命令可用 | 用 `Command`，不写 `Click` |
| 需要读控件本体（如滚回顶部） | `Click` + 代码后置 |
| 事件处理器 | 命名 `Xxx_Click` / `Xxx_Requested`，只做转发，逻辑进 ViewModel |
| 代码后置文件 | `*.axaml.cs`，与 `*.axaml` 同名同目录 |

代码后置不得包含业务判断；出现 `if (state == ...)` 就说明逻辑放错了层。

## 8. 自查

- 每个 `.axaml` 都有 `x:DataType`？
- 有没有字面色？有的话注释是否给了原型出处？
- 文件是否超过 400 行？
- 显隐联动是否都有注释？
