# 性能与 Native AOT（界面侧）

> 目标：界面改动不能破坏首版 Native AOT 与帧预算。每次加控件、加绑定、加序列化类型都要过一遍本文件。

## 1. 帧预算

| 项 | 预算 |
| --- | --- |
| 单帧自绘 | ≤ 4ms（1080p） |
| UI 线程（说话中） | ≤ 12% 单核 |
| UI 线程（空闲） | ≤ 2% 单核 |
| 内存（动画对象） | ≤ 8MB |

超标时按顺序处理：减少绘制层 → 减少无效 `InvalidateVisual` → 降帧率（仅远程会话）。

## 2. 布局稳定

| 规则 | 原因 |
| --- | --- |
| 数值读数定宽 | 否则拖动滑块时数字位数变化导致整行重排 |
| 显隐用 `IsVisible` 而非 `Opacity=0` | 前者不占位，后者仍参与布局但不可见，容易被误当成占位 |
| 需要占位保持时用固定 `MinHeight` | 避免加载切换时页面跳动 |
| 不给动态文本写 `Width="Auto"` 的父级 `Grid` 列 | 会周期性重排 |

## 3. AOT 硬约束（界面侧）

| 禁止 | 替代 |
| --- | --- |
| `dynamic` | 强类型 |
| 反射构造控件 | XAML 或显式 `new` |
| 运行时 `Type.GetType(name)` 注册控件 | 静态注册 |
| 未登记的 `JsonSerializer.Serialize(obj)` | 用 `JsonSerializerContext` + `JsonTypeInfo` |
| `Assembly.Load` / 插件式界面 | 编译期固定 |
| `Enum.Parse` 频繁调用 | 缓存或 switch |

`HistoryJsonContext` 是现有唯一界面侧序列化上下文，新增历史相关类型必须登记。

## 4. 图像与几何

- 全部图标走矢量路径，不加载位图（少一条解码路径，且任意 DPI 锐利）。
- `StreamGeometry` 静态缓存，不在 `Render` 内重建。
- 不用 `RenderTargetBitmap` 做缓存（尺寸/DPI 变化不失效）。

## 5. 绑定性能

| 规则 | 说明 |
| --- | --- |
| `x:DataType` 必写 | 启用编译期绑定，避免运行时反射 |
| 不在 `ItemTemplate` 里绑定大对象整体 | 只绑用到的属性 |
| 长列表必须虚拟化 | `VirtualizingStackPanel` |
| 避免在 `Render` 里读绑定值 | 每帧触发绑定求值 |

## 6. 线程

| 规则 | 说明 |
| --- | --- |
| UI 线程不阻塞 | 禁止 `.Result` / `.Wait()`（架构测试 AT-13） |
| 后台结果回 UI 用 `Dispatcher.UIThread.Post` | 或 `UiDispatch` 封装 |
| 音频与推理不在 UI 线程 | 各自后台线程 + Channel |
| 日志不阻塞 UI | 文件写入在后台 |

## 7. 发布验证

| 项 | 要求 |
| --- | --- |
| 目标 RID | `win-x64`、`osx-x64`、`osx-arm64`、`linux-x64`、`linux-arm64` |
| 发布模式 | Self-Contained + Native AOT |
| 本仓源码警告 | 编译/裁剪警告即失败，不允许压制 IL2026/IL3050 |
| 第三方 ILC 警告 | 只允许 `build/aot-warnings.txt` 已登记条目；未登记即失败 |
| 界面验证 | 每个 RID 至少跑一次「启动 → 打开设置 → 切换页 → 触发胶囊」 |

### 7.1 警告的双层拦截

| 阶段 | 机制 | 落点 |
| --- | --- | --- |
| 日常构建 | `IsAotCompatible=true` 开启裁剪/AOT 分析器，`TreatWarningsAsErrors` 直接报错 | `src/Directory.Build.props` |
| AOT 发布 | 只放宽 `IlcTreatWarningsAsErrors`（不关总开关），再对照基线逐条判定 ILC 警告 | `scripts/release.ps1` 的 `Assert-OwnWarnings` / `Assert-AotWarnings` |

为什么分两层：`IsAotCompatible` 只分析**本仓代码**，看不见被引用程序集内部；而 `ILC` 链分析会把第三方（如 LLamaSharp）内部的可疑调用也报出来。前者靠分析器当场拦，后者只能靠基线记账。

### 7.2 第三方 ILC 警告基线的用法

| 场景 | 做法 |
| --- | --- |
| 新增依赖或升级版本后出现新 ILC 警告 | 先查能否消除（换 API / 源码生成）；确实不可修才登记到 `build/aot-warnings.txt`，并写明「本仓为何不调用该路径」 |
| 升级后基线条目不再触发 | 脚本会列出陈旧条目，确认后删除，不留作万能放行 |
| 供应商子进程 | 不引用 LLamaSharp，实测零 ILC 警告，因此不适用基线，任何 ILC 警告即失败 |
| 测试工程 | 不参与 AOT 发布，不开启分析器（断言与反射代码天然触发 IL 警告） |

## 8. 界面改动的自查

1. 新增控件是否引入反射/动态？
2. 新增 JSON 类型是否登记到对应的 `JsonSerializerContext`？
3. 长列表是否虚拟化？
4. 新增动画是否挂在统一时钟上？
5. 是否新增了每帧执行的分配（`new` 结构体以外的对象）？

## 9. 相关代码

`Desktop/History/HistoryJsonContext.cs`、`Desktop/Shell/FrameCadence.cs`、`Desktop/Shell/UiDispatch.cs`、`src/Directory.Build.props`（`TreatWarningsAsErrors`）。
