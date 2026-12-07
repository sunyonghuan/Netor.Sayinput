# 04 界面实现

从规范落到代码的写法：XAML 结构、绑定、自绘控件、主题刷新、文案、DPI、AOT。这一组决定「代码经不经得起架构测试与跨平台」。

| 文件 | 内容 |
| --- | --- |
| [01-XAML结构规范.md](./01-XAML结构规范.md) | 根元素、`x:DataType`、文件长度与拆分、注释要求 |
| [02-绑定与命令.md](./02-绑定与命令.md) | `Bindable`、`RelayCommand`、绑定写法与禁止项 |
| [03-自绘控件与模板.md](./03-自绘控件与模板.md) | 何时自绘、空模板、`StyleKeyOverride`、绘制约定 |
| [04-主题刷新与调色板.md](./04-主题刷新与调色板.md) | `ShellPalette.Changed` 订阅与退订纪律 |
| [05-文案与可访问性.md](./05-文案与可访问性.md) | 文案落点、AT-08、`AutomationProperties`、键盘 |
| [06-DPI与窗口行为.md](./06-DPI与窗口行为.md) | 逻辑/物理像素、置顶、不抢焦点、标题常量 |
| [07-性能与AOT.md](./07-性能与AOT.md) | 帧预算、布局稳定、AOT 禁用清单 |

## 最常踩的三处

1. 忘了 `x:DataType`，绑定编译期不检查。
2. 自绘控件忘了在 `Detached` 退订 `ShellPalette.Changed`。
3. ViewModel 里写了中文，架构测试直接失败。

## 维护

`01` 与 `02` 的条款变更要同步检查 `AppIdentityTests` / `UiTextTests` / `ProjectConventionTests` 是否仍然覆盖。
