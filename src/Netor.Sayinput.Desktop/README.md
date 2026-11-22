# Netor.Sayinput.Desktop

宿主工程：Avalonia + TKCode.Arc 界面、托盘、单实例，以及唯一的依赖注入组合根。

## 用途与边界

- 存：应用入口 `Program`、`CompositionRoot`（服务注册）、悬浮胶囊、面板、设置页、托盘的视图与视图模型、Avalonia 主题与 Arc 动效、单实例互斥、任务计划自启入口。
- 不存：业务编排（属 `Application`）、领域模型与接口（属 `Domain`）、平台实现细节（属 `Infrastructure`）。
- 无主窗口打扰是产品前提：本工程默认不弹主窗体，交互集中在悬浮胶囊、面板与托盘。

## 依赖与组合根

- 引用 `Application` 与 `Domain`；**唯一允许**引用 `Infrastructure` 的位置是 `CompositionRoot`。
- 组合根职责：绑定 `Domain` 接口到 `Infrastructure` 实现、按配置选择进程内推理或 HTTP 降级、启动 `Application` 的常驻服务与状态机。
- 其他任何类出现对 `Infrastructure` 的引用即视为设计错误，评审时直接打回。

## 界面约束

- **禁止 WebView2**：进程内不得出现 `msedgewebview2.exe`，界面全部 Avalonia + Arc 原生绘制。
- **禁止 GIF 动效**：动画一律用 Arc 属性动画实时计算，不使用预渲染帧序列。
- 交互设计依据 `docs/项目总纲/策划/05-界面与交互设计.md`；动效参数变更须先改文档。

## 使用方式

工程文件尚未创建，暂无经过验证的启动命令。工程落地后由 `build/` 与 `scripts/` 提供构建、启动入口，命令实测通过才写入 `src/README.md` 与根 `README.md`。

## 维护规则

- 遵循 MVVM：视图只做绑定与呈现，业务判断放视图模型或 `Application`。
- 视图模型不直接调用 `Infrastructure` 类型，一律通过 `Domain` 接口。
- UI 线程上禁止同步等待推理与音频操作的结果。
- 人工维护，随源码提交 Git。
