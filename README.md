# Netor.Sayinput

<div align="center">

**按住一个键，说一段话，松开——光标处直接得到一段「整理成书面语」的文字。**

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)
![Avalonia](https://img.shields.io/badge/Avalonia-8B44AC)
![Native AOT](https://img.shields.io/badge/Native-AOT-00C853)
![跨平台](https://img.shields.io/badge/Windows%20%7C%20macOS%20%7C%20Linux-lightgrey)
![MIT 协议](https://img.shields.io/badge/License-MIT-blue)

[为什么做 Sayinput](#为什么做-sayinput) · [和精品比](#和精品比) · [谁适合用](#谁适合用) · [核心能力](#核心能力) · [快速开始](#快速开始)

</div>

---

## 为什么做 Sayinput

**打字，追不上想法。**

写了二十年代码、天天对着键盘的人，最烦两件事：一是**打字太累**——长篇大论敲下来，手酸、思路还被打断；二是**语音输入不省心**——开着它就得忍受各种干扰，切来切去，比打字还累。

而市面上现成的语音输入，踩过坑的都知道有三宗「罪」：

1. **按量付费，越用越肉疼**。云端语音识别按 API 计费，说得多花得多，长期用是一笔不小的账。
2. **「嗯、啊、那个、就是说」也要你买单**。原始转写把口头禅、重复、语病一字不落地吐出来，这些废话不仅污染正文，还实实在在烧着你的 token。
3. **结果困在别的软件里**。转写工具、速记应用各干各的，出来的文字还得自己复制、粘贴、再改，来回切换，干扰不断。

于是有了 **Sayinput**——一款**输入法级别的语音输入工具**：

- **纯本地推理**：语音不出本机，不碰云端、不靠网络、无订阅、不按 token 计费。
- **落进当前输入框**：定位前台光标，说完整理好直接回填，可选自动回车，不打断你的工作流。
- **本地 LoRA 整理成书面语**：「嗯啊」这类口头禅在整理阶段就被清掉，出来就是能直接发的文字。

它最初是本地语音输入精品 [Saymore](https://github.com/frankzch/Saymore) 的 C# 原生重写版。旧版理念很好，但背着 WebView 内核、启动慢、按下热键到出字有延迟、单文件上千行难维护。于是这一次，我们用 **C# / .NET 10 + Avalonia 原生绘制 + Native AOT**，从内存、响应、可维护性上彻底重做。

---

## 和精品比

| 维度 | 网易叭哥说 | Wispr Flow | Saymore | **Sayinput** |
| --- | --- | --- | --- | --- |
| 转写在哪跑 | 云端 | 云端（专有 Canto-2） | 本地 | **本地** |
| 网络与隐私 | 上传云端，宣称不留存、不训练 | 上传云端（SOC2 / HIPAA 认证） | 纯本地，不上传 | **纯本地，不上传，离线可用** |
| 成本 | 终身免费（闭源，依赖网络） | 付费订阅 | 免费开源 | **免费开源（MIT），无订阅** |
| 平台 | Windows / macOS / Android / iOS / 鸿蒙 | Mac / Windows / iPhone / Android | 仅 Windows | **Windows / macOS / Linux，五个桌面发布目标** |
| 结果去向 | 全局跨应用回填 | 任意可输入处回填 | 本地回填 | **定位前台输入框，直接回填，可选自动回车** |
| 文本处理 | 云端 AI 净化排版、翻译、自定义词库 | 云端润色、100+ 语言、词汇学习 | 本地润色 / 邮件整理 | **本地四人格 LoRA 整理成书面语** |
| 技术底座 | 闭源云端 | 闭源云端 | Python + WebView、启动慢、单文件难维护 | **C# / .NET 10 + Avalonia + Native AOT，原生、毫秒级响应** |

> 三款精品各有千秋：叭哥说与 Wispr Flow 胜在多端、多语言，但都要把声音交到云端；Saymore 是 Sayinput 的精神前身，本仓库正是它的一次技术重生——保留「纯本地、不上云」的初心，修掉技术债，并补上跨平台与输入法级回填。

---

## 谁适合用

只要你还得用键盘敲字，Sayinput 就能帮你把手解放出来：

- **职场人**：写邮件、周报、方案、会议纪要，开口就出稿，口头禅自动清理，出来就是能直接发的书面语。
- **开发者**：写代码注释、Commit Message、PR 描述、技术文档，中英混输不出戏，专业名词一次识别对。
- **重度聊天用户**：微信、钉钉、飞书、Slack 里打长段文字，说完直接落进当前聊天框，不用复制粘贴来回切。
- **手酸、打字慢、想法快过手速的人**：按住说、松开就成文，比键盘快数倍，思路不再被敲字打断。

---

## 核心能力

| 能力 | 说明 |
| --- | --- |
| 按住说话（PTT） | 按住组合键（默认 `左Win + 左Alt`）说话，松开即整理并回填；含预录与尾音保护 |
| 语音唤醒 | 说唤醒词（默认「小月」）进入聆听态，静默超时自动休眠 |
| 语音切句 | Silero VAD 按静音自动切句，长段听写边说话边出字 |
| 转写与过滤 | Qwen3-ASR 转写，置信度过滤、中英限定、日韩误识别丢弃 |
| 文本整理 | 合一 LoRA 四人格：小范围、深度、邮件、00后 |
| 面板缓冲 | 玻璃面板累积未发送文字，可手改、可逐句回退 |
| 命令词 | 「发送」「回退」「清空」「整理」「休眠」「退出」等语音命令 |
| 回填注入 | 定位前台可编辑控件，粘贴或复制，可选自动回车 |
| 语音反馈 | 唤醒应答、错误提示、催办播报，跨平台 TTS 适配 |
| 提醒与催办 | 定时提醒、对话式创建、循环催办直到应答「知道了」 |
| 热词偏置 | 静态术语、屏幕上下文提词、历史发送热词学习 |
| 悬浮胶囊与托盘 | 常驻状态圆环、托盘菜单、单实例、开机自启 |
| 设置页与历史页 | 可视化配置；识别记录可浏览与导出 |

---

## 技术栈

- **语言与运行时**：C# / .NET 10，**Native AOT** 发布（Self-Contained，无运行时依赖）
- **界面**：Avalonia + TKCode.Arc UI，MVVM，原生绘制（无 WebView，无 GIF 动效）
- **推理**：进程内 GGUF（Qwen3-ASR-1.7B + mmproj），整理为合一 LoRA；HTTP 仅作可配置降级
- **音频**：按平台适配采集 + Silero VAD v5；唤醒用 sherpa-onnx 流式 KWS（可选）
- **系统集成**：全局热键、焦点定位、剪贴板注入、单实例、开机自启，统一走平台适配层

---

## 快速开始

**想直接用？** 首个正式版 0.1.0（win-x64）已发布，为 Self-Contained + Native AOT：即装即用、无需运行时、无需联网。其余平台（macOS / Linux）在对应原生系统构建后即可使用。

**想从源码构建？**（面向开发者）

1. **环境**：安装 .NET 10 SDK（版本由 `global.json` 锁定，当前 `10.0.404`）。
2. **模型**：按 `docs/项目总纲/策划/06-推理引擎方案.md` §7 的清单，把模型资产放入 `models/`（ASR GGUF、mmproj、整理 LoRA、VAD、KWS，约 1.6 GB，不入库）。
3. **构建**（在 `src/` 执行）：`dotnet build Netor.Sayinput.slnx`
4. **一键调试启动**（在仓库根执行）：`debug.cmd`（或 `pwsh scripts/debug.ps1 -Detached`）。脚本会自动补齐供应商子进程、构建并启动，退出时打印日志尾部；参数见 `scripts/README.md`。
5. **测试**（在 `src/` 执行）：`dotnet test Netor.Sayinput.slnx`
6. **发布**：仓库根 `release.cmd`（Windows）/ `release.sh`（macOS、Linux）。

完整目录结构、常用命令与维护约定见 [文档中心](./docs/README.md) 与 [AI 协作规范](./AGENTS.md)。

---

## 文档导航

- [文档中心与索引](./docs/README.md)
- [项目总纲](./docs/项目总纲/README.md)：需求、架构、流程、设计、测试、计划
- [文档模板](./docs/文档模板/README.md)
- [AI 协作规范](./AGENTS.md)

---

## 开源协议

本项目采用 [MIT License](./LICENSE)，版权所有 © 2026 白明（白三明）。

## 关于作者

**白明**（道号白三明）—— AI 工程师 · 架构师 · 程序员 · CTO。

20 年从业经验，行业先驱，多次荣获国家级创新奖励；横跨技术、架构与创业一线，带过团队、做过产品，也一直在写代码。

业余投身前沿科技研究，致力于修行与科技的融合探索，坚信「科学修行、文明飞升」。发扬道家文化，弘扬华夏精神。

**人生信条**：人只要还有一口气在，就应当自强不息。

<div align="center">

**微信联系**

<img src="res/images/wechat.jpg" width="200" alt="微信二维码" />

*扫码添加微信，交流技术与修行*

</div>

---

## 致谢

感谢以下开源项目：

- [.NET](https://github.com/dotnet/runtime) - 运行时
- [Avalonia](https://github.com/AvaloniaUI/Avalonia) - UI 框架
- [LLamaSharp](https://github.com/SciSharp/LLamaSharp) - 进程内 GGUF 推理
- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) - 流式唤醒词模型
- [Silero VAD](https://github.com/snakers4/silero-vad) - 语音活动检测

---

由 Netor.ai 团队 ❤️ 出品
