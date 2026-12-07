# P0 执行单：先解耦 ShellViewModel 与应用层

**实施状态：未开始，0/8 步完成。下一步：S1 冻结行为基线。** 本单是[模块替换方案](../策划/01-模块替换方案.md)的第一批，不是实施报告。完成的判据是：用假端口即可驱动 Shell 的读写行为，换回真实端口后桌面行为不变。仅把四个旧依赖包进一个容器再交给 UI，不算完成。

本批保留现有进程、状态机、唯一事件队列、桌面 Tick、界面绑定和设置页。不迁移 `SessionRuntime`，不改 ASR、Polish 引擎、TTS、注入器、配置格式或平台协议。窗口开关、托盘、主题、动画、编辑框草稿仍归 Desktop。

## 进度登记

|顺序|负责人（角色）|前置|当前状态|应交付的证据|
|---|---|---|---|---|
|S1 行为基线|桌面开发、测试|可读取当前工作区|未开始|调用清单、基线结果|
|S2 应用契约|应用开发、架构评审|S1 完成|未开始|端口签名、字段映射|
|S3 状态读取与会话命令|应用开发|S2 完成|未开始|快照及事件映射测试|
|S4 面板编辑与输出|应用开发|S3 完成|未开始|复制竞态、编辑释放测试|
|S5 隔离历史读取|桌面开发|S4 完成|未开始|历史查询对照结果|
|S6 切换 Shell 与组合根|桌面开发|S5 完成|未开始|真实注册可解析、替身可构造|
|S7 自动化回归|测试、架构评审|S6 完成|未开始|测试结果、依赖检查|
|S8 桌面验收与交接|桌面开发、验收人|S7 完成|未开始|平台记录、遗留项、放行结论|

开始时登记实际负责人，状态改为「进行中」；满足该步完成条件才改「已完成」并更新顶部计数。失败标「受阻」并登记失败用例和解除条件；跳过需写原因及批准人，不计为通过。实施时在 `docs/版本开发/0.2.0/构架重构/记录/` 新建日期命名的记录，按「步骤｜日期｜环境/命令｜预期/实际｜证据｜下一步」追加。下文新增文件为建议名，已存在等价实现先复用，不创建平行体系。

## S1　冻结现状，不改生产文件

- 从仓库根运行 `git status --short`，记录已有改动；读 `src/Netor.Sayinput.Desktop/ViewModels/ShellViewModel{,.Copy,.Panel}.cs`（三个文件）、`Composition/CompositionRoot.cs`（Desktop 内）及 `Shell/DesktopSession.cs`。记录构造时历史加载、Tick 调度、按钮与托盘入口、属性通知及编辑时显示策略。用 `rg -n 'ShellViewModel|SendCommand|CopyCommand|HistoryDays' src` 找出构造点和绑定，避免只改主 partial。
- 测试负责人在获准执行验证后，改代码前先跑 S7 列出的现有项目，记录预存失败。重点截取「编辑中点复制」「写剪贴板期间出现新文本」「发送未入队」的原行为，不用真实用户文本。
- **完成条件：**记录列出每个旧依赖的消费者、保留行为、基线是否可复现。基线已有失败须区分与本批的关系，不能把它当成本批通过。

## S2　定义 UI 可用的最小契约

在 `src/Netor.Sayinput.Application/` 的 `Session/` 下按类型建文件（建议如下）。这些是进程内用例，不是对外协议；不增项目、包或反射注册。

|拟新增文件|如何定义、谁使用|
|---|---|
|`ISessionCommands.cs`|给 UI `TrySend(autoEnter)`、`TrySleep()`；结果区分已接收、未接收/不适用，接收不等于回填成功。不暴露通用 `Post(event)`。|
|`ISessionStateReader.cs`、`SessionViewSnapshot.cs`|只读 `Read()`；带状态、说话标记、预热剩余秒数、电平、运行报告、告警和输出失败信息。复用安全的只读值，不向 UI 交出状态机或可变集合。|
|`ITextBufferQueries.cs`|读取现有面板快照或其只读投影：冻结、整理、原始预览、低置信、是否为空。不得通过返回值修改缓冲。|
|`IPanelCommands.cs`|清空、按指定模式异步整理、开始编辑、按句柄保存或取消。返回初始文本和不透明编辑标识，不外传 `TextBufferEdit`；无编辑可用时明确返回空结果。|
|`IOutputActions.cs`|仅显式复制最终文本；异步结果至少区分空文本未操作、成功、失败/未确认。由用例处理条件清空，不让 UI 接触剪贴板或自行补偿。|

**完成条件：**评审端口签名可覆盖 S1 清单；Domain 不反向引用 Application，Application 不引用 Desktop、Avalonia 或基础设施实现。

## S3　实现快照与会话命令，不新增消费者

- 新增 `Application/Session/SessionStateReader.cs`、`SessionCommands.cs`（以下层名均相对 `src/Netor.Sayinput.*` 对应项目）。`Read()` 从现有 `AppStateMachine.Current` 读取一次；空电平集为 0，否则取最大值。面板读取单独从缓冲取快照；不声称两次读取是原子事务。
- 将 `RequestSend` 的事件构造移到命令适配器：保留 `SendSource.PanelButton`、每次新请求 ID 和自动回车选项，仅调用原 `TryPost` 一次。`TrySleep` 检查实时状态，仅 Listening 时投递 `IdleTimeoutEvent("tray")`。队列满或关闭不重投、不绕过入口直接转移状态。
- **完成条件：**伪入口能断言参数、次数和拒收结果；非 Listening 不发休眠事件。原 `PipelineHostedService`、`PipelineChannel`、状态转移表无需修改。

## S4　将有副作用的面板操作移入用例

- 新增 `Application/Session/PanelActions.cs` 实现面板读写端口。复用 `ITextBufferService`。开始编辑成功后由适配器持有原编辑对象；保存只调用一次 Save，取消释放；过期或重复句柄不得覆盖新编辑。会话结束释放未完成编辑。UI 仅持标识和输入草稿。原忙态（Transcribing、Polishing、Injecting）或编辑中不得整理；保留模式解析失败回退 Light 与异步调用。
- 新增 `Application/Session/OutputActions.cs`，迁入 `ShellViewModel.Copy.cs` 的条件顺序：UI 先保存正在编辑的草稿，用例再取最终文本；空白直接返回，不改变原失败提示。异步写入后仅在 `Written` 且当前最终文本仍等于送写文本时清空；此时若仍 Listening 才请求休眠。写入失败、未确认或异常保留缓冲；写入期间内容变化，即使复制成功也不清新内容、不休眠。不要把手动复制接成注入失败时的自动重试。
- **完成条件：**用可延迟完成的假剪贴板复现文本变化与失败分支；取消编辑无数据丢失，第二次可重新开始编辑。两项用例共享同一缓冲实例。

## S5　让 Shell 的构造和刷新不依赖真实历史目录

- 现有 `Desktop/History/HistoryIndex.cs` 与 `HistoryDay.cs` 负责历史读取和界面数据。此批不改历史格式或把 Desktop 类型搬进 Application。新增 `Desktop/History/IHistoryQuery.cs` 与 `FileHistoryQuery.cs`：前者按搜索词返回只读日列表，后者保存组合根解析的目录并委托 `HistoryIndex.Load`。这是历史模块的局部接缝，不是会话命令。
- **完成条件：**用临时样本比较新旧查询的日期顺序、过滤及空目录结果；假查询无需文件系统即可返回首屏及搜索结果。

## S6　一次切换构造函数、所有 partial 与 DI

|修改文件|具体操作|
|---|---|
|`Desktop/ViewModels/ShellViewModel.cs`|移除 `_machine/_buffer/_ingress/_clipboard/_historyDirectory` 与具体编辑对象。构造注入 S2 端口、历史查询和原 `SettingsViewModel`。`Tick()` 改读两份快照，保留编辑中不覆盖草稿、派生属性通知、告警动效与输出提示。发送、休眠、整理、清空、编辑逐项改调命令；首屏和搜索走历史查询。|
|`Desktop/ViewModels/ShellViewModel.Copy.cs`|仅保留草稿提交、等待复制用例、按结果更新 `CopyFailed` 和 UI 通知；不再读取文本、清缓冲或再次请求休眠。|
|`Desktop/ViewModels/ShellViewModel.Panel.cs`|核对状态文案、画刷依赖的新旧值一致；无须改动则保持原样。不要把画刷、主题或 `ShellMotion` 搬入应用层。|
|`Desktop/Composition/CompositionRoot.cs`|显式注册新适配器，多个端口映射到同一有状态实例，复用现有状态机、缓冲和入口。原 `PathResolver` 结果传给 `FileHistoryQuery`。更新 `new ShellViewModel(...)`，不让 VM 接触 `IServiceProvider`。|

**完成条件：**现有 AXAML、托盘命令名、Tick 调用方式不变；实际解析一次 Shell，不能只凭 `ValidateOnBuild` 判断工厂可用。生产构造和替身构造使用同一签名，不留旧依赖旁路。

## S7　自动化回归及边界守护

- 新增 `src/tests/Netor.Sayinput.Desktop.Tests/ShellViewModelTests.cs`：端口替身驱动状态和 Tick；验证编辑期间文字不被覆盖、结束后恢复刷新，发送透传自动回车、手动复制先保存、空文本不改提示、复制失败保留提示、历史首屏与查询。设置依赖用内存替身组装，不加载模型、音频、系统剪贴板或用户目录。
- 在 `src/tests/Netor.Sayinput.Application.Tests/` 新增 `SessionCommandsTests.cs`、`PanelActionsTests.cs`、`OutputActionsTests.cs`，验证 S3/S4 各分支，包括队列拒收无重试、整理门控及延迟写入期间缓冲改变。新增 `SessionStateReaderTests.cs` 核对电平与告警映射。
- 扩展 `src/tests/Netor.Sayinput.Architecture.Tests/DependencyRuleTests.cs`：对全部 Shell partial 禁止四个旧依赖、通用事件构造和服务定位器；不得把合法的组合根也列入禁区。保留 `StateMachineWriterTests` 原规则。
- 建议验证命令（工作目录 `src/`，待实施时执行，各项目分别记录结果）：

```powershell
dotnet build Netor.Sayinput.slnx
dotnet test tests/Netor.Sayinput.Application.Tests
dotnet test tests/Netor.Sayinput.Desktop.Tests
dotnet test tests/Netor.Sayinput.Architecture.Tests
```

**完成条件：**新增用例全部通过，与 S1 比无新增失败；未运行不能记为通过。架构测试之外需人工检查，防止旧依赖藏进改名的通用门面。

## S8　人工验收、失败处置与下批入口

1. 在 wrmwldh 先记录 OS、RID 和构建标识，启动桌面端；用样本文本逐项走：打开面板、编辑保存/取消、整理、手动复制、发送、托盘休眠、历史过滤。逐项对照 S1；检查窗口、提示、缓冲和目标输入框，尤其确认没有重复回填。
2. 对难以人工稳定触发的剪贴板竞争、未知注入结果，以可重复的测试证据补充，不将替身验证写成真实平台验证。lrmfc、mzx 若环境不可用，最后列为待验，写明所需环境、负责人和补验项，不据此宣称跨平台通过。
3. 若切换后出现数据丢失、重复发送或 UI 阻塞，停止放行；保留失败记录，只撤回本批 S6 接线及对应构造改动至 S1 基线，不重置整个工作区。保留独立适配器及测试用于复现，修正后从失败步骤复验。
4. **完成条件：**验收人在记录中给出通过/受阻及平台例外，补齐实际变更文件与命令结果。确认主平台通过、无未解释行为差异后，再单独开 `SessionRuntime` 迁移执行单；不得借本批直接开始下一模块。

## 文件台账

本次编制仅新增本执行单并更新同目录 `README.md`。S2–S7 所列 `.cs` 文件是计划修改清单，不表示已经创建或修改。实施收尾用实际 Git 差异核对计划清单，将新增、修改及原计划无需改的文件分别登记到验收记录中。
