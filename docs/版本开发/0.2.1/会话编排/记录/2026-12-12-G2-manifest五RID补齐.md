# G-2 实时 Provider manifest 五 RID 补齐 · 执行与验收记录

- 日期：2026-12-12
- 验收人：技术总监
- 版本：0.2.1 / 功能目录 `docs/版本开发/0.2.1/会话编排/`
- 代码基线：`master` @ `8c2a43e`
- 缺口来源：[0.2.1 助理模式验收报告](./2026-12-10-0.2.1助理模式验收报告.md) §6 的 G-2 行

## 1. 任务与验收标准

- 目标：`speechs/moss-live-realtime/manifest.json` 与 `speechs/qwen-realtime/manifest.json` 的 `runtimes` 由仅 `win-x64` 补齐为五 RID（`win-x64`、`osx-x64`、`osx-arm64`、`linux-x64`、`linux-arm64`）。
- 验收标准：两个 manifest 的 `runtimes` 齐备五 RID，且 `ManifestConsistencyTests` 通过。
- 边界：只改两个 manifest 的 `runtimes` 数组；不改 `version`、`fields`、`commands`、`capabilities`、`description` 等其他字段；不改 `src/` 源码；不新建目录；不发布产物。

## 2. 派发表

| 任务 | 显示名 | agentName | id | jobId | 复用/新建 | 终态 |
| --- | --- | --- | --- | --- | --- | --- |
| 补齐两 manifest runtimes 至五 RID | 软件工程师 | 01M78YD0ZAC6J2PR04ZNQWWMMD | 01M78YD0ZAC6J2PR04ZNQWWMMD | 7ed9b5b45d8b4664ab2632d76238156b | 复用 | completed |

## 3. 执行与核验

- 软件工程师返回 result 仅一句「两个 manifest 已补齐五 RID，ManifestConsistencyTests 全部 8 项通过、0 失败」，未回传 runtimes 内容、测试命令、执行目录与耗时。按验收口径，不以其自述作为唯一证据。
- 技术总监独立读文件核验：
  - `speechs/qwen-realtime/manifest.json`：`runtimes` 已为五 RID，`entry` 依次为 `win-x64/QwenRealtime.exe`、`osx-x64/QwenRealtime`、`osx-arm64/QwenRealtime`、`linux-x64/QwenRealtime`、`linux-arm64/QwenRealtime`。
  - `speechs/moss-live-realtime/manifest.json`：`runtimes` 已为五 RID，`entry` 依次为 `win-x64/MossLiveRealtime.exe`、`osx-x64/MossLiveRealtime`、`osx-arm64/MossLiveRealtime`、`linux-x64/MossLiveRealtime`、`linux-arm64/MossLiveRealtime`。
- 技术总监独立执行（工作目录 `e:/netor.me/netor.sayinput`）：
  - `dotnet test src/tests/Netor.Sayinput.Architecture.Tests/Netor.Sayinput.Architecture.Tests.csproj --filter ManifestConsistencyTests`
  - 结果：`exitCode=0`，通过 8、失败 0、跳过 0、总计 8、耗时 70 ms。

## 4. 验收结论

**通过。** 两个实时 manifest 的 `runtimes` 已补齐五 RID，`ManifestConsistencyTests` 8/8 通过。子智能体证据不足，经技术总监读文件 + 独立跑测试补足后判定合格。

## 5. 备注

- 本记录为文档，未改任何 `src/`、`scripts/` 代码；manifest 改动未提交（与既有未提交文档同列待用户处置）。
- 五 RID 是任务要求本身；`ManifestConsistencyTests` 只校验 runtimes 非空、RID 合法且不重复、entry 首段等于 rid，本身不强制五 RID，故以「补齐五 RID + 测试通过」双重标准验收。
