# Provider 工程骨架 6a 提案

状态：待评审提案（步骤 6a 设计建议部分）。现状事实由技术总监调查核实（2026-12-08），本文直接引用，未重复调查。本文不构成任何迁移、命名或依赖变更的批准；裁定项见 §3。上游方案见[03-实时音频Provider项目骨架与工具边界](./03-实时音频Provider项目骨架与工具边界.md)，协议见 realtime 双工协议 v1。

## 1. 现状（已核实事实）

### 1.1 现有 Provider 工程

| 项 | 事实 |
| --- | --- |
| `src/providers/` 现有工程 | `Netor.Sayinput.Providers.Echo` / `.Mosslive` / `.QianwenAsr`（后两者为 ASR 听写，零迁移约束） |
| Mosslive.csproj 关键属性 | `OutputType=Exe`；`AssemblyName=Mosslive`（等于 provider id 连字符段名，与 `speechs/mosslive/manifest.json` 的 `runtimes[].entry` 逐字一致）；`PlatformTarget=AnyCPU`（覆盖 Directory.Build.props 的 x64，避免 arm64 RID 下 NETSDK1032）；`PublishAot=true`；`InvariantGlobalization=true`；`OptimizationPreference=Size`；`Version=0.1.0`（与 manifest 一致，`ManifestConsistencyTests` 校验） |
| Mosslive 唯一 ProjectReference | `Netor.Sayinput.Domain`（注释：帧编解码/载荷模型/错误码与主进程同一份实现不复制——指 ASR stdio v2 协议在 Domain） |

### 1.2 解决方案与构建基线

| 项 | 事实 |
| --- | --- |
| slnx 挂接 | `/speechs/` 文件夹挂三个 Provider；`/tests/` 挂各 Tests（含 `Providers.Mosslive.Tests`、`Providers.QianwenAsr.Tests`）；根挂 Application / Cli / Desktop / Domain / Infrastructure |
| Directory.Build.props | `net10.0`；`TreatWarningsAsErrors`；非 `.Tests` 工程 `IsAotCompatible=true`（IL2026/IL3050 构建期报错） |

### 1.3 realtime v1 协议代码位置

| 项 | 事实 |
| --- | --- |
| 位置 | `src/Netor.Sayinput.Infrastructure/Realtime/`，共 6 文件：`RealtimeFrameType`、`RealtimeFrameCodec` + `.Audio` partial、`RealtimePayloads.Upstream` / `.Downstream`、`RealtimeJsonContext` |
| 测试覆盖 | 由 `Infrastructure.Tests` 覆盖 |
| 硬约束 | Provider 不得引用 Infrastructure |

推论：realtime 协议代码已被三方需要（Infrastructure 主进程侧 + 两家新 Provider），03 文档 §4.1「仅在跨进程共享确有必要时新增 RealtimeProtocol」的触发条件已成立；但承载方式（迁移 / 链接 / 不建）仍需裁定。

## 2. 设计建议

### 2a. RealtimeProtocol 独立工程建否

三方案对照（评价维度：协议唯一实现、AOT 兼容、既有测试不破坏、改动量）：

| 维度 | ① 新建类库 + 文件迁移 | ② 新建类库 + Compile Include 链接 | ③ 不建工程，Provider csproj 直接链接源文件 |
| --- | --- | --- | --- |
| 协议实现份数 | 源码 1 份、二进制 1 份（真唯一实现） | 源码 1 份、二进制 3 份（类库 + Infrastructure 各自编译） | 源码 1 份、二进制 3 份（Infrastructure + 两 Provider） |
| AOT / JsonContext | 单一 `RealtimeJsonContext`，源生成登记一处 | 三份程序集各生成一份 context，类型同名但程序集身份不同 | 同②，且无统一程序集承载版本 |
| 既有测试 | 需处理 Realtime 测试归属与 internal 可见性（见下） | `Infrastructure.Tests` 零改动（仍测 Infrastructure 自己编译的副本） | `Infrastructure.Tests` 零改动 |
| 改动量 | 中：6 文件迁移 + 3 处引用 + slnx + 测试调整 | 小～中：新工程 + 链接项，但留双份编译 | 最小：仅两 Provider csproj 加链接项 |
| 主要风险 | 迁移属高影响操作须授权；漏改引用即断构建 | 类型身份分裂：若日后 Infrastructure 改为引用类库，同名类型冲突需二次清理；类库副本无测试直接覆盖（测的是 Infrastructure 副本）；InternalsVisibleTo 需按程序集名分别配置 | 无版本化协议程序集，边界靠约定；Provider csproj 相对路径伸进 Infrastructure 目录，物理耦合脆弱；同②的三份编译漂移风险 |

**推荐序：① > ③ > ②。**

- **首选 ①**：realtime v1 是跨进程 wire contract，与 ASR 协议在 Domain 的「同一份实现不复制」原则同构——协议类型和 `JsonSerializerContext` 只应有一个程序集身份。三方引用同一类库后，协议升版（v2 协商）只改一处，`ManifestConsistencyTests` 之外可加协议快照测试统一覆盖。类库只依赖 BCL（03 §4.1 边界），`IsAotCompatible=true` 自然生效，无供应商内容。
- **① 的迁移映射（提案，未执行）**：

  | 源 | 目标 |
  | --- | --- |
  | `src/Netor.Sayinput.Infrastructure/Realtime/RealtimeFrameType.cs` | `src/Netor.Sayinput.RealtimeProtocol/RealtimeFrameType.cs` |
  | `src/Netor.Sayinput.Infrastructure/Realtime/RealtimeFrameCodec.cs` | `src/Netor.Sayinput.RealtimeProtocol/RealtimeFrameCodec.cs` |
  | `src/Netor.Sayinput.Infrastructure/Realtime/RealtimeFrameCodec.Audio.cs` | `src/Netor.Sayinput.RealtimeProtocol/RealtimeFrameCodec.Audio.cs` |
  | `src/Netor.Sayinput.Infrastructure/Realtime/RealtimePayloads.Upstream.cs` | `src/Netor.Sayinput.RealtimeProtocol/RealtimePayloads.Upstream.cs` |
  | `src/Netor.Sayinput.Infrastructure/Realtime/RealtimePayloads.Downstream.cs` | `src/Netor.Sayinput.RealtimeProtocol/RealtimePayloads.Downstream.cs` |
  | `src/Netor.Sayinput.Infrastructure/Realtime/RealtimeJsonContext.cs` | `src/Netor.Sayinput.RealtimeProtocol/RealtimeJsonContext.cs` |

  配套影响：命名空间建议保持原值不变（命名空间不必随程序集改名），使 Infrastructure 侧消费代码与 `Infrastructure.Tests` 的 using 零改动；Infrastructure 增加对 RealtimeProtocol 的 ProjectReference；若 6 文件含 internal 类型且测试依赖 `InternalsVisibleTo("Netor.Sayinput.Infrastructure.Tests")`，须在新类库补同名 IVT（实施前核对，本文未核实文件内可见性）。
- **① 下 Realtime 测试文件归属，两个子选项**：
  - **①-T1（推荐）随迁**：`Infrastructure.Tests` 中 Realtime 相关测试文件移入新建 `Netor.Sayinput.RealtimeProtocol.Tests`（挂 slnx `/tests/`），协议测试与被测程序集对齐，Infrastructure.Tests 只留主进程侧集成路径测试。需列出测试文件级映射后执行，同属迁移授权范围。
  - **①-T2 暂留**：测试留在 Infrastructure.Tests，经 Infrastructure 的传递引用继续编译运行（命名空间不变 + IVT 补齐即可），迁移分两步走，改动更小但测试归属长期错位。
- **备选 ③（迁移未获授权时的降级）**：两 Provider csproj 用 `<Compile Include="../Netor.Sayinput.Infrastructure/Realtime/*.cs" Link="Realtime/%(Filename)%(Extension)" />` 链接源码，零迁移、零新工程、既有测试零影响。代价是三份编译、无协议程序集版本锚点；应在 csproj 注释与本提案登记「临时形态，待授权后收敛到 ①」，且 6 文件必须保持 BCL-only（现状即如此），否则会把 Infrastructure 依赖拖进 Provider。
- **不推荐 ②**：兼有 ① 的新工程成本与 ③ 的多份编译缺点；类库副本无测试直接覆盖，且为日后收敛埋下同名类型冲突，属「两头不讨好」的中间态。

### 2b. 两家新 Provider 命名与 id（待裁定）

沿用既有规则：工程名 `Netor.Sayinput.Providers.<PascalName>`；`AssemblyName=<PascalName>`＝provider id 连字符段逐段 Pascal 拼接；`speechs/<id>/manifest.json` 的 `runtimes[].entry` 与 AssemblyName 逐字一致；csproj 复制 Mosslive 六项关键属性（Exe / AnyCPU / PublishAot / InvariantGlobalization / Size / Version 与 manifest 同步）。

| 项 | 推荐 | 备选 | 理由 |
| --- | --- | --- | --- |
| MOSS 实时 id | **`moss-live-realtime`**（新目录 `speechs/moss-live-realtime/`，工程 `Netor.Sayinput.Providers.MossLiveRealtime`，AssemblyName `MossLiveRealtime`） | `mosslive-realtime`（与既有 id `mosslive` 品牌连写一致，AssemblyName `MossliveRealtime`） | 与 03 §4 候选骨架 `MossLiveRealtime` 对齐；同一上游不同协议＝独立 id + 独立 manifest + 独立能力声明（03 §2/§5 明确要求），不复用 `mosslive` 目录 |
| 是否复用 mosslive 目录加能力 | **不复用** | 复用目录、manifest 加 realtime 能力段 | 复用会把 ASR 与 realtime 的版本、entry、能力协商、`ManifestConsistencyTests` 校验耦在一个 manifest 里，违反「ASR 契约不静默扩展为 S2S」与 ASR 零迁移约束；且升级 realtime 会波及已验收的听写部署 |
| 千问实时 id | **`qwen-realtime`**（工程 `Netor.Sayinput.Providers.QwenRealtime`，AssemblyName `QwenRealtime`） | `qianwen-realtime`（与既有 `qianwen-asr` 拼写族一致） | 03 §4 候选名即 QwenRealtime，且 Qwen 为官方品牌拼写；代价是与既有 `qianwen-asr` 拼写不一致——此不一致是存量事实，不建议为对齐而改既有 id（零迁移）。**拼写取舍标待裁定** |

### 2c. 测试工程、slnx 挂接与发布脚本接入点（指位置类型，不实施）

- **测试工程**：每家新 Provider 建 `Netor.Sayinput.Providers.<PascalName>.Tests`，物理位置与既有 `Providers.Mosslive.Tests` 同层级同惯例（03 §4 画的是 `src/tests/providers/` 子目录，既有测试是否已在该子目录未核实，实施时以既有实际布局为准，不另起新惯例）。覆盖：realtime 协议映射、CLI 命令 JSON/退出码、生命周期、AOT 序列化往返；真实供应商调用显式标记为集成测试。选 ① 时另建 `Netor.Sayinput.RealtimeProtocol.Tests`（见 ①-T1）。
- **slnx 挂接**：两新 Provider 挂 `/speechs/` 文件夹（与既有三 Provider 并列）；各 Tests 挂 `/tests/`；选 ① 时 `Netor.Sayinput.RealtimeProtocol` 挂根（与 Domain/Infrastructure 并列，属主进程共享类库而非 Provider）。
- **scripts/release.ps1 接入点（类型）**：① Provider 发布清单/矩阵处——新增两条目，各按五 RID（win-x64 / osx-x64 / osx-arm64 / linux-x64 / linux-arm64）Self-Contained + Native AOT 发布；② 产物落位处——输出到 `speechs/<新id>/`，与 manifest 同目录；③ manifest 一致性校验处——新 id 纳入 Version/entry 校验范围。另有 CI/AOT 发布矩阵与模块编号登记（03 §6 未决项 6），不在本提案实施。

### 2d. 依赖图（按推荐方案 ① + 新 id 绘制）

```mermaid
graph TD
    Desktop[Netor.Sayinput.Desktop<br/>CompositionRoot 唯一接触 Infrastructure]
    Application[Netor.Sayinput.Application]
    Domain[Netor.Sayinput.Domain<br/>ASR stdio v2 协议]
    Infrastructure[Netor.Sayinput.Infrastructure<br/>RealtimeProviderProcessHost / 麦克风采集]
    RP[Netor.Sayinput.RealtimeProtocol 新增<br/>realtime v1 帧/载荷/JsonContext，BCL-only]
    MLR[Providers.MossLiveRealtime 新增<br/>speechs/moss-live-realtime/]
    QWR[Providers.QwenRealtime 新增<br/>speechs/qwen-realtime/]
    ML[Providers.Mosslive 既有零迁移]
    QA[Providers.QianwenAsr 既有零迁移]

    Desktop --> Application --> Domain
    Desktop --> Infrastructure
    Infrastructure --> Domain
    Infrastructure --> RP
    MLR --> RP
    QWR --> RP
    ML --> Domain
    QA --> Domain
    MLR -.->|可选：仅当复用错误码/CLI 基座且其在 Domain，实施前核实| Domain
    QWR -.-> Domain
```

说明：Provider 不引用 Infrastructure / Application / Desktop；实线为确定依赖，虚线为待核实可选项；既有 Mosslive / QianwenAsr 依赖不动。Infrastructure 与 Provider 之间只有 stdio 进程边界（realtime v1），无程序集互引。

## 3. 待裁定项清单

| # | 事项 | 选项 | 本提案倾向 |
| --- | --- | --- | --- |
| 1 | RealtimeProtocol 承载方案 | ①迁移建库 / ②链接建库 / ③仅链接不建库 | ①；未授权迁移则临时 ③ |
| 2 | 是否授权 6 文件迁移（§2a 映射表，高影响操作） | 授权 / 不授权 | 建议授权，随方案 ① 一并裁定 |
| 3 | Realtime 测试文件是否随迁 | ①-T1 随迁建 RealtimeProtocol.Tests / ①-T2 暂留 Infrastructure.Tests | ①-T1 |
| 4 | MOSS 实时 id 拼写 | `moss-live-realtime` / `mosslive-realtime` | `moss-live-realtime`（对齐 03 候选名） |
| 5 | 千问实时 id 拼写 | `qwen-realtime` / `qianwen-realtime` | `qwen-realtime`（对齐 03 候选名与官方品牌） |
| 6 | 是否确认不复用 `speechs/mosslive/` 目录（独立 id + manifest） | 独立 / 复用 | 独立 |
| 7 | 新 Provider 是否引用 Domain（错误码/CLI 基座位置未核实） | 引用 / 仅 RealtimeProtocol | 实施前核实 `ProviderCliRunner` 等基座位置后定 |
| 8 | 新测试工程物理层级（沿用既有布局 vs 03 的 tests/providers/ 子目录） | 沿用既有 / 按 03 | 沿用既有实际布局，实施时核对 |

裁定后由执行步骤落地：建工程 / 迁移 / slnx / release.ps1 接入均不在本提案执行；本提案未改任何既有文件、未构建、未提交。
裁定后由执行步骤落地：建工程 / 迁移 / slnx / release.ps1 接入均不在本提案执行；本提案未改任何既有文件、未构建、未提交。

## 4. 技术总监裁定（2026-12-08）

| # | 事项 | 裁定 | 依据 |
| --- | --- | --- | --- |
| 1 | RealtimeProtocol 承载方案 | **采③降级形态（Compile Include 链接，零迁移）**，在提案中登记为临时形态，待迁移授权后收敛到① | 文件迁移属高影响操作须用户明确授权（AGENTS.md §4），本轮未获授权；③零迁移、既有测试零影响，可立即推进不阻塞 |
| 2 | 6 文件迁移授权 | **待用户授权**，列入交付报告待决项 | 同上 |
| 3 | Realtime 测试归属 | 随裁定 1：测试暂留 Infrastructure.Tests（等价①-T2）；收敛到①时再议随迁 | 零迁移形态下测试不动 |
| 4 | MOSS 实时 id | **`moss-live-realtime`**，工程 `Netor.Sayinput.Providers.MossLiveRealtime`，AssemblyName `MossLiveRealtime` | 对齐策划 03 候选名 |
| 5 | 千问实时 id | **`qwen-realtime`**，工程 `Netor.Sayinput.Providers.QwenRealtime`，AssemblyName `QwenRealtime` | 对齐策划 03 候选名与官方品牌；既有 qianwen-asr 拼写为存量事实不动 |
| 6 | 不复用 speechs/mosslive/ | **确认独立 id + 独立 manifest** | ASR 契约不静默扩展为 S2S；避免波及已验收听写部署 |
| 7 | 新 Provider 是否引用 Domain | **仅链接 realtime 6 文件，不引用 Domain**（已核实：ProviderCliRunner 在 Infrastructure 属主进程侧；既有 Provider 引 Domain 是为 ASR stdio v2 协议在 Domain.Speech，realtime v1 协议不在 Domain）；若实施中发现需复用 Domain 错误码等基座，回报技术总监再裁 | 本轮已核实 Program.cs 与 csproj；realtime 帧/载荷/JsonContext 自足 BCL-only |
| 8 | 新测试工程物理层级 | **沿用既有布局** `src/tests/Netor.Sayinput.Providers.<PascalName>.Tests/` | 既有 Providers.Mosslive.Tests 即此布局，不另起惯例 |

实施补充约束（6c 派发时随指令下发）：
- 链接项写法：`<Compile Include="../../Netor.Sayinput.Infrastructure/Realtime/*.cs" Link="Realtime/%(Filename)%(Extension)" />`（相对路径以 Provider 工程目录为准，实施时核对）；csproj 注释登记「临时形态：realtime 协议源文件链接自 Infrastructure，待迁移授权后收敛到独立 RealtimeProtocol 工程（策划 05 裁定 1）」。
- 命名空间保持 `Netor.Sayinput.Infrastructure.Realtime` 不变（链接编译不改源文件）；`RealtimeJsonContext` 为 internal，各程序集独立生成源生成副本，无 IVT 需求（已核实 6 文件仅此一处 internal，Provider 侧自用不受影响）。
- 6 文件必须保持 BCL-only；任何人往其中加 Infrastructure 依赖即破坏 Provider 编译，视为设计错误。
- 新 Provider csproj 复制 Mosslive 六项关键属性（Exe / AnyCPU / PublishAot / InvariantGlobalization / OptimizationPreference=Size / Version 与 manifest 同步）；不写死 StripSymbols。
- speechs/<新id>/ 本轮只建 manifest.json（能力声明按策划 03 与协议 v1：realtimeProtocolVersion=1），二进制产物归发布步骤；ManifestConsistencyTests 若按目录枚举需同步覆盖新 id（实施时核对既有校验范围）。