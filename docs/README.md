# Sayinput 策划文档集

> 项目代号：**Sayinput**（Saymore 的 C# 原生重写版）
> 目标平台：Windows 10 1809+ / Windows 11 x64
> 技术栈：.NET 10 + Avalonia + TKCode.Arc UI + 进程内推理

---

## 1. 文档索引

| 编号 | 文档 | 内容 | 读者 |
|---|---|---|---|
| 00 | 00-项目总览.md | 项目定位、目标、范围、非目标、术语表、现状基线 | 全体 |
| 01 | 01-需求规格说明.md | 功能需求 FR、非功能需求 NFR、验收标准 | 产品 / 开发 / 测试 |
| 02 | 02-系统架构设计.md | 分层架构、模块划分、依赖方向、DI 容器、线程模型 | 架构 / 开发 |
| 03 | 03-工作流程设计.md | **核心**：全局状态机 + 标准流程图 | 全体（必读） |
| 04 | 04-模块详细设计.md | 每模块接口契约、类型定义、关键算法 | 开发 |
| 05 | 05-界面与交互设计.md | 悬浮胶囊、玻璃面板、设置页、托盘、动效 | 开发 |
| 06 | 06-推理引擎方案.md | 进程内 vs HTTP 双实现、Spike 计划、许可证 | 架构 |
| 07 | 07-数据与配置规范.md | 目录布局、config schema、迁移策略、日志格式 | 开发 / 运维 |
| 08 | 08-测试计划.md | 测试分层、状态机覆盖矩阵、性能基线 | 测试 |
| 09 | 09-实施计划与风险.md | WBS、工时、里程碑、风险登记册 | 管理 |

---

## 2. 仓库目录

```
E:\Netor.me\Netor.Sayinput\
├─ README.md      仓库入口（目录结构、命令、规范来源）
├─ AGENTS.md      AI 协作规范
├─ docs\          策划与设计文档（本目录）
│  └─ development\  本地目录 README 与功能文件夹初始化模板
├─ models\        模型资产（不入库，按 06 文档从制品库/发行包获取）
├─ resources\     图标、提示音等静态资源（不入库，可随发行包分发）
├─ .tfs\          本机 TFS 工作区配置与凭据（不入库）
└─ .tmp\          可清理的日志与测试输出（不入库）
```

`src/`、`tests/`、`scripts/`、`build/`、`releases/`、`tools/`、`res/`、`deploy/` 待源码工程落地时按《项目结构与命名规范》建立，不在文档阶段创建空目录。

### 2.0 文档组织约定

- 本目录现有 `00`~`09` 为跨功能策划总纲，保持编号与阅读顺序不变。
- 新增功能按 `docs/<功能名称>/` 建文件夹，每个功能文件夹包含 `策划/`、`执行/`、`记录/`、`备档/` 四类子目录，并各自带 `README.md`。
- 四类子目录与文件夹 README 的初始化模板见 [development/README.md](./development/README.md)。
- 目录与文件命名遵循《项目结构与命名规范》：文档用清晰主题名，有阅读顺序时用两位数字前缀。

### 2.1 models 目录现状（已校验）

| 文件 | 大小 | 用途 | 必需 |
|---|---|---|---|
| `Qwen3-ASR-1.7B-GGUF/Qwen3-ASR-1.7B-IQ4_NL.gguf` | 1177.0 MB | ASR 主模型（LLM 解码器），IQ4_NL 与训练 QLoRA nf4 码本对齐 | 是 |
| `Qwen3-ASR-1.7B-GGUF/mmproj-Qwen3-ASR-1.7B-Q8_0.gguf` | 339.2 MB | 音频编码器（多模态投影） | 是 |
| `polish_lora/multi-lora.gguf` | 33.3 MB | 合一整理 LoRA（保守/深度/邮件/00后，靠 system 切人格） | 是 |
| `polish_lora/extract-lora.gguf` | 33.3 MB | 屏幕提词 LoRA | 可选 |
| `polish_lora/reminder-lora.gguf` | 33.3 MB | 提醒解析 LoRA | 可选 |
| `polish_lora/basic_prompt.txt` | <1 KB | 保守整理训练时 system 提示词（训推一致） | 是 |
| `polish_lora/mail_prompt.txt` | <1 KB | 邮件整理提示词 | 是 |
| `polish_lora/genz_prompt.txt` | <1 KB | 00后整理提示词 | 是 |
| `silero_vad.onnx` | 2.2 MB | Silero VAD v5 语音活动检测 | 是 |
| `kws-model/*.onnx` | 37.1 MB | sherpa-onnx 流式 KWS 唤醒词模型（chunk-8/chunk-16，含 int8） | 可选 |
| `kws-model/tokens.txt`、`en.phone` | 3.2 MB | KWS 分词与音素表 | 可选 |

**已发现缺口**：`polish_lora/deep_prompt.txt` 在源仓库不存在，旧版 `polish/local.py` 会回退到 `basic_prompt.txt`。重写须明确：要么补齐该文件，要么在「深度整理」人格上显式降级并记录日志（见 07 文档 §5.3）。

---

## 3. 阅读顺序建议

- 第一次接触项目：00 → 03 → 02
- 要动手写代码：03 → 02 → 04 → 07
- 要排期 / 评估：00 → 09
- 要做测试：01 → 08 → 03

---

## 4. 关键约束（全体必守）

1. **禁止 WebView2**。全部界面用 Avalonia + TKCode.Arc 原生绘制，不得嵌入任何浏览器内核。
2. **禁止 GIF 动效**。所有动画用 Arc 的 spring motion 属性动画实时计算绘制。
3. **推理不得硬依赖 HTTP**。默认进程内加载模型；HTTP 仅作为可配置的降级实现。
4. **TTS 必须后台异步**。合成与播放都在后台线程，不得阻塞 UI 线程与音频采集线程。
5. **依赖只能向内**。UI → Application → Domain；Infrastructure 实现 Domain 定义的接口。
6. **状态机转移必须有单元测试**。这是重写唯一无法从旧代码"照抄"的部分。
7. **禁止文字流程图**。所有流程必须用 Mermaid 标准流程图（`flowchart` / `stateDiagram-v2` / `sequenceDiagram`）表达。

---

## 5. 与旧版（Saymore / Python）的关系

本重写**不是**逐行翻译，而是：

- **保留**：全部用户可见行为与交互手感（命令词、面板缓冲、回退、四人格整理、提醒模式、催办）
- **重写**：运行骨架（多线程 + 全局 dict → DI 容器 + 显式状态机 + Channel 管道）
- **替换**：技术实现（pywebview → Avalonia；llama-server 子进程 → 进程内推理；ctypes Win32 → P/Invoke 封装层）

旧版代码基线：`e:\opensourse\saymore-main`，45 个 Python 文件、9345 行、16 个测试文件 1577 行。

旧版作为**行为对照物**保留，直到验收通过（见 09 文档 §6 验收清单）。
