# speechs —— 语音供应商适配子进程

本目录随程序发布，**只读**。每个子目录是一个独立的语音供应商适配器，主程序不为任何供应商写代码分支。

## 目录结构

```text
speechs/
├─ README.md
└─ <providerId>/                    ← 目录名必须等于 manifest.json 的 id
   ├─ manifest.json                 ← 入库保留全部 RID；发布产物只留当前 RID
   ├─ win-x64/provider.exe
   ├─ osx-x64/provider
   ├─ osx-arm64/provider
   ├─ linux-x64/provider
   └─ linux-arm64/provider
```

`<providerId>` 必须匹配 `^[a-z0-9][a-z0-9-]{1,48}$`。

## 硬性要求

1. **按 RID 分子目录**：可执行文件放在 `<providerId>/<rid>/` 下，manifest 的 `entry` 写 `<rid>/provider`（Windows 加 `.exe`）。不分子目录会让多平台产物互相覆盖。
2. **一律 Self-Contained + Native AOT 单文件**：产物中不得出现 `*.dll`、`*.deps.json`、`*.runtimeconfig.json`、`hostfxr*`。发布脚本会扫描并拒绝非 AOT 产物。
3. **stdout 语义互斥**：`serve` 模式只输出二进制帧；CLI 模式只输出单行结果 JSON。日志一律走 stderr。
4. **不输出配置值**：stderr 不得打印 API Key、Token、请求头等配置内容。

## 自检清单

新增或修改 provider 后逐项确认：

- [ ] `manifest.json` 的 `id` 等于目录名
- [ ] `manifest.json` 的 `version` 等于子进程 csproj 的 `Version`
- [ ] `commands[].name` 在子进程代码里都有对应分支
- [ ] `capabilities.partial` 与子进程实际行为一致（`snapshot` / `delta` / `none`）
- [ ] 五平台产物均已发布到对应 RID 子目录
- [ ] `dotnet test` 中 `ManifestValidatorTests` 全通过

## 契约文档

- 帧级协议：[03-stdio桥接契约](../docs/构架重构/策划/03-stdio桥接契约.md)
- manifest 与 CLI：[05-语音供应商manifest与CLI契约](../docs/构架重构/策划/05-语音供应商manifest与CLI契约.md)
- 定位与决策：[02-语音桥接子进程规划](../docs/构架重构/策划/02-语音桥接子进程规划.md)
