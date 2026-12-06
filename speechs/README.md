# speechs —— 语音供应商适配子进程

本目录随程序发布，**只读**。每个子目录是一个独立的语音供应商适配器，主程序不为任何供应商写代码分支。

```text
speechs/
├─ README.md
├─ echo/                             ← 占位验证器：不做真实转写，只回显帧数与字节数
├─ mosslive/                         ← MOSS-Live 实时转写（真实供应商）
└─ qianwen-asr/                      ← 千问（阿里云百炼）实时转写（真实供应商）
   ├─ manifest.json                 ← 入库保留全部 RID；发布产物只留当前 RID
   ├─ win-x64/QianwenAsr.exe
   ├─ osx-x64/QianwenAsr
   ├─ osx-arm64/QianwenAsr
   ├─ linux-x64/QianwenAsr
   └─ linux-arm64/QianwenAsr
```

`<providerId>` 必须匹配 `^[a-z0-9][a-z0-9-]{1,48}$`。

| 目录 | 定位 | 上游 |
| --- | --- | --- |
| `echo` | 帧层占位验证器，不做真实转写 | 无（本地回显） |
| `mosslive` | 真实实时语音转文字 | MOSS-Live（`wss://api.mosi.cn/v1/realtime`） |
| `qianwen-asr` | 真实实时语音转文字 | 阿里云百炼千问（`wss://maas.qianwenaiapi.com/api-ws/v1/inference`） |

`mosslive` 只取上行转写文本（`input.transcript.updated` / `.done` → `Partial` / `Final`），
服务端下发的音频与模型回答全部丢弃。配置需填 API Key；`ping` 命令会用当前配置真实建连一次，
`models` 命令取回可用模型列表填进设置页「模型 ID」下拉（05 §5.5）。

`qianwen-asr` 走 Qwen-Audio-ASR-Message 协议（`run-task` → 二进制 PCM → `finish-task`），
按 `sentence_id` 把 `result-generated` 翻成 `Partial` / `Final`；`sentence_end=true` 才是终稿。
服务端不返回音频。`ping` 真实建连到 `task-started` 即断开，`models` 返回内置候选清单
（百炼没有按接口类型过滤的查询接口，拉全量只会让用户选到不可用的模型）。

## 硬性要求

1. **可执行体名用段名**：文件名等于 provider id 的连字符分段逐段首字母大写后拼接，Windows 加 `.exe`（05 §3.2）。`echo` → `Echo(.exe)`；`mosslive` → `Mosslive(.exe)`；`qianwen-asr` → `QianwenAsr(.exe)`。csproj 的 `AssemblyName` 与 manifest 的 `runtimes[].entry` 必须逐字一致，发布脚本按同一规则推导文件名并捕获缺失。
2. **按 RID 分子目录**：可执行文件放在 `<providerId>/<rid>/` 下，`entry` 写 `<rid>/<段名>`。不分子目录会让多平台产物互相覆盖。
3. **单文件原生可执行体**：产物中不得出现 `*.dll`、`*.deps.json`、`*.runtimeconfig.json`、`hostfxr*`、`coreclr*`。.NET 实现必须 `Self-Contained + PublishAot`；其他语言产出原生二进制天然满足。发布脚本会扫描并拒绝不合规产物。
4. **stdout 语义互斥**：`serve` 模式只输出二进制帧；CLI 模式只输出单行结果 JSON。日志一律走 stderr。
5. **不输出配置值**：stderr 不得打印 API Key、Token、请求头等配置内容。

## 自检清单

新增或修改 provider 后逐项确认：

- [ ] `manifest.json` 的 `id` 等于目录名
- [ ] `manifest.json` 的 `version` 等于子进程 csproj 的 `Version`
- [ ] 子进程 csproj 的 `AssemblyName` 等于 id 的段名拼接，manifest 每条 `entry` 与之逐字一致
- [ ] `commands[].name` 在子进程代码里都有对应分支
- [ ] `fields[].choices.command` 指向的命令已声明，且输出带 `data.choices`
- [ ] `commands[].icon` 取值在 05 §6.1 白名单内（或留空）
- [ ] `capabilities.partial` 声明为 `snapshot`（主进程只按覆盖式处理，`delta` 会把文本拆碎）
- [ ] 五平台产物均已发布到对应 RID 子目录
- [ ] `dotnet test` 中 `ManifestValidatorTests` 全通过

## 契约文档

**接入开发请看**：[语音供应商开发规范](../docs/开发接口/语音供应商/README.md)——一份以主进程真实行为为准的完整契约，含 manifest、stdio 帧协议、CLI 与配置，适用于任意实现语言。

设计背景与决策记录：

- 帧级协议设计：[03-stdio桥接契约](../docs/构架重构/策划/03-stdio桥接契约.md)
- manifest 与 CLI 设计：[05-语音供应商manifest与CLI契约](../docs/构架重构/策划/05-语音供应商manifest与CLI契约.md)
- 定位与决策：[02-语音桥接子进程规划](../docs/构架重构/策划/02-语音桥接子进程规划.md)

设计文档与开发规范冲突时以开发规范为准（差异清单见规范 README §5）。
