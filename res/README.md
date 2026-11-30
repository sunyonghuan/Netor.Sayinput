# res

静态资源与素材目录（《项目结构与命名规范》§二 的固定基础目录名）。

## 用途与边界

- 存：图标源文件、提示音、界面动效参数所需的小体积素材、随产品分发的静态内容，以及它们的来源与授权说明。
- 不存：模型资产（→ `models/`，体积约 1.6 GB 且不入库）、构建与发布产物（→ `releases/`）、代码（→ `src/`）。
- 判定标准：需要随产品分发、体积小到可以入库的资源放这里。

## 与 `resources/` 的关系（重要）

仓库当前同时存在 `res/` 与 `resources/`，两者职责必须区分清楚，不得混用：

| 目录 | 用途 | Git 策略 | 依据 |
| --- | --- | --- | --- |
| `res/` | 规范指定的基础目录；小体积、需入库、随产品分发的资源与说明 | 跟踪 | 《项目结构与命名规范》§二、§4.1 |
| `resources/` | 既有的运行时素材目录，存放体积大、可重建、不随源码分发的资源 | 整个目录忽略 | `.gitignore`、`AGENTS.md` §4 |

约定：**入库的小资源进 `res/`，可重建的大素材留 `resources/`**。若后续确认 `resources/` 可并入 `models/` 或统一到 `res/` 的结构，须先出映射与影响清单再迁移，不擅自合并。

## 文件说明

已入库：

| 资源 | 大小 | 说明 | 生成方式 | 对应文档 |
| --- | --- | --- | --- | --- |
| `kws/pinyin-table.bin` | 45457 B | 汉字→声母+带调韵母读音表，供唤醒词转 KWS 音素串。格式 v1，覆盖 U+4E00–U+9FFF 共 20992 字，1379 个音节 | `python scripts/new-pinyin-table.py`（pypinyin 0.55.0 导出） | `04-模块详细设计.md` §2.2.1、`语音唤醒/策划/01-唤醒词关键词生成规范.md` §10 |
| `images/wechat.jpg` | 108737 B | 作者微信二维码，README「关于作者」引用 | 从 Netor.Madorin 的 `Res/images/wechat.jpg` 拷贝（作者自有） | `README.md` |
| `icons/app.ico` | 35617 B | 应用图标（PE 资源）：Windows 资源管理器与任务栏 | `python scripts/new-app-icons.py --promote A-mic-caret` | `05-界面与交互设计.md` §6.1、`发布/策划/发布流程.md` §5 |
| `icons/app.png` | 61654 B | 应用图标（窗口）：Avalonia 运行时，三平台 | 同上 | 同上 |
| `icons/app.icns` | 140507 B | 应用图标（macOS）：`.app` bundle 的 `Contents/Resources` | 同上 | 同上 |

`kws/pinyin-table.bin` 细节：

- SHA256：`ea41f241737c026e836b36e8e9df3264c2660bc2496d15ab13f909f2aab73bf8`
- 编译为嵌入资源，运行时只读，**不落在用户数据目录、不允许用户修改**
- 不压缩：C# 侧用 `BinaryPrimitives` 直接读定长字段，无解压依赖、无序列化框架、Native AOT 安全
- 换 pypinyin 版本后必须重生并重跑听觉验证，否则读音可能与已验证样本漂移

规划中（尚未落地）：

| 资源 | 说明 | 对应文档 |
| --- | --- | --- |
| 提示音 | 唤醒应答、错误提示、催办开始等短音效 | `05-界面与交互设计.md`、`04-模块详细设计.md` |
| 主题与动效参数 | 颜色、圆角、时长等可调的视觉参数 | `05-界面与交互设计.md` |

## 生成命令

读音表重生（在仓库根执行）：

- `python scripts/new-pinyin-table.py` —— 生成并自检，覆盖写入 `res/kws/pinyin-table.bin`
- `python scripts/new-pinyin-table.py --check` —— 只校验现有表与当前 pypinyin 是否一致，不写文件

图标（在仓库根执行，需 Pillow）：

- `python scripts/new-app-icons.py` —— 生成 6 个候选到 `resources/icons/candidates/`，含对比板
- `python scripts/new-app-icons.py --promote <候选名>` —— 把选定候选写入 `res/icons/app.ico`、`app.png`、`app.icns`

**已选定 `A-mic-caret`**（麦克风 + 金色文字光标）。同一图形的矢量版本在
`src/Netor.Sayinput.Desktop/Shell/BrandGlyph.cs`，供悬浮胶囊与托盘现画；改图标时必须同步改那里，
否则任务栏、窗口、胶囊、托盘会变成两套图案。`AppIdentityTests` 会检查胶囊与托盘确实用了 `BrandGlyph`。

其余资源落地后须在 `src/` 工程中配置为 `EmbeddedResource` / `Resource` 或 `Content` 并说明是否参与 AOT 发布；界面加载路径写进 `05-界面与交互设计.md`。

## 维护规则

- 每个资源必须能说明来源与授权：自产、开源（写明许可证）、或已获授权。禁止放入来源不明的素材。
- **禁止 GIF 动效**：动画一律由 Arc 属性动画实时计算，本目录不存预渲染帧序列（`AGENTS.md` §2.4 第 2 条）。
- 单个文件超过 1 MB 须先评估是否应移出仓库。
- 新增或替换资源时同步更新本文件清单。
