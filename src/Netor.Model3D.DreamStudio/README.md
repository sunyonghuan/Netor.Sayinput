# Netor.Model3D.DreamStudio

独立 Windows 三维角色工作台 T-DS01。使用 .NET 10、Avalonia 12.1.6 和 TKCode.Arc.Graphics3D.Controls 1.3.0 的 `Viewport3D`。模型由 C# 按成年女性人台比例、挂点和部件生成，`q-v1` 仅作旧工作包的兼容标识，通过 Arc 的单一视口帧时钟更新。内置 2 位角色、34 件部件、3 套搭配和 5 个动作。

## 试用

本机双击 `releases/DreamStudio/win-x64/Netor.Model3D.DreamStudio.exe` 或 `Local-win-x64` 下同名程序，默认调节程序旁 `models/02-Hairless.obj`。这是独立安装的本机副本，不依赖当前工作目录或 `.tmp`。请保留原始模型备份；清理或替换整个程序目录前请另存副本。便携包只带 EXE、3 个 DLL 和说明，完整解压后需自行放置有权使用的模型，缺失或损坏时留在调参窗口，修复后用 `Ctrl+R` 重读。

开发环境：在仓库根 `models/DreamStudio/02-Hairless.obj` 单独存放本机模型。Debug、Release 构建时仅在输出目录缺少该文件时补齐 `models/02-Hairless.obj`，不覆盖已有副本。F5 或直接运行 EXE 时不要传旧工作包路径。发布目录需要单独安装模型，`dotnet publish` 不打包本机文件。

### 原工作台

用 `--workspace`、指定工作包目录或双击本机 `打开原工作台.cmd` 进入。以下内置角色功能不适用于外部 OBJ。

首次启动没有工作包时，显示身高 168 cm、约 7.5 头身的成年女性哑光灰色人台。两个内置角色初始都没有头发、服装、鞋袜或配饰。若之前已保存穿搭，程序按工作包恢复。

- 右侧半透明 Arc 面板有 11 个选项卡，窄窗可通过「全部栏目」直达各页。F6 收起或展开面板。在「模型参数」按厘米调节身高。拖动场景旋转，滚轮缩放；「场景」页可切换正侧背和网格、坐标轴。地面主格 30 cm。
- 在上装、下装、头饰、配饰或鞋袜页点击图片和名称所在行穿戴，再点同一行卸下。「套装」先试穿，选择「确认穿戴」后生效。原有绛雪穿搭在「套装」的「绛雪山茶」中。
- F7 播放挥袖，F8 定格 810 ms，F9 切换角色左袖。按「恢复素模」清除本角色穿戴和临时试穿，保留体型与动作时刻。Ctrl+Z 撤销、Ctrl+Y 重做。
- 「动画」页可调整循环、倍速与时间轴。定格后选择微笑，输入权重后点击「写入权重」；编辑的是共享动作，想保留原片段时先复制。
- Ctrl+S 保存至程序旁的 `data/studio.json`。清空穿戴后保存，再次打开仍是素模。Ctrl+R 重载。损坏包首次加载时提示并回退；运行中重载失败保留现场。显式保存使用同目录临时文件和备份，发现外部变化先询问。

`Storage/default.json` 是内置的 UTF-8 JSON 样例，`schemaVersion: 1`、`rig: q-v1`。可调参数和轨道见 `Model/PackageRules.cs`，形状和槽位见 `Model/Wardrobe.cs`。镜头、临时试穿、试表情、时间游标和倍速等预览状态不写入工作包。

本机实窗截图位于 `releases/DreamStudio/preview-540cab90/`，不属于运行依赖。

## 构建与验证

在仓库根目录执行（Windows x64、.NET SDK 10 和 Native AOT 本机 C++ 工具链）：

```powershell
dotnet build src/Netor.Model3D.DreamStudio -c Release
dotnet test src/tests/Netor.Model3D.DreamStudio.Tests -c Release
dotnet publish src/Netor.Model3D.DreamStudio -c Release -r win-x64 --self-contained true -p:PublishAot=true -o releases/DreamStudio/win-x64
```

测试项目使用 MSTest，含数据、装配、编辑、播放、人体几何和镜头构图用例。此版为最小可用工作台，使用程序曲面和关节分组，未实现完整布料物理、左右独立体型和全部细部参数。验证记录见[素模与工作台修订](../../docs/版本开发/0.3.0/三维助理/记录/2026-12-18-素模与工作台修订.md)。

## 设计依据

- [工作台与启动规则](../../docs/版本开发/0.3.0/三维助理/策划/00-DreamStudio第一阶段策划.md)
- [动画与时间轴](../../docs/版本开发/0.3.0/三维助理/策划/04-动画与时间轴.md)
- [架构、依赖与数据边界](../../docs/版本开发/0.3.0/三维助理/策划/05-DreamStudio工作台架构与契约.md)
- [第一阶段执行步骤](../../docs/版本开发/0.3.0/三维助理/执行/01-DreamStudio第一阶段执行步骤.md)

## 本地参考网格（独立检查模式）

在仓库根运行 `./scripts/preview-dreamstudio-mesh.ps1`，或直接执行 `./src/Netor.Model3D.DreamStudio/bin/Release/net10.0/Netor.Model3D.DreamStudio.exe --mesh <本机OBJ路径> [其他OBJ路径...]`。显式网格参数优先于本机默认。仅支持带法线、预先三角化的 OBJ，不在应用内解析 FBX。参见[契约和输入上限](../../docs/版本开发/0.3.0/三维助理/策划/15-本地参考网格预览.md)。

数字键 1–8 选择输入，左键拖转、右键或中键平移、滚轮缩放、R 复位、Ctrl+R 重载。点三角形看源面号、三顶点编号和坐标。显示缩放不改变读数；不同文件各自按包围盒归一化，保持镜头不等于绝对坐标对齐。仅离线查看，不写工作包，切回原工作台后按原流程处理默认工作区。

### 本机模型调参（Windows x64 Release、Native AOT）

在原工作台用右侧底部「打开 OBJ 调参」或 `Ctrl+Shift+O` 在独立窗口打开本机三角 OBJ。也可以在仓库根运行 `./scripts/preview-dreamstudio-mesh.ps1 -Workbench`，或直接传 `--shape-mesh <单个本地 OBJ>`。选用有权使用与修改的 Y 向上、Z 向前、双臂自然下垂的模型。局部权重按本机 02 无发版估计，不能替代任意模型的专业绑定。

- 模型：整体、肩胸腰髋、臂手、腿足、皮肤材质。身高默认 168 cm 为预览标定。总腿长联动大腿和小腿，保留两段比例，不单独保存。手指作为一组伸缩。材质为灰模整体调色与光泽，不加载 UV、贴图。
- 五官：切入近景，支持头宽、下脸宽、颧骨宽度、下颌宽度、下巴前突、眼距、鼻尖前突、嘴宽，以及颧骨前突、眼窝深度、鼻高、鼻梁高度、鼻翼宽度、嘴唇前突、额头高度与前突、下巴长度、耳朵高度与外展，返回模型页恢复全身视角。合计 49 个独立键和总腿长联动；未绑定项禁用。外部模型尚不支持角色换装、独立表情或动作。
- 组标题按钮复原本组，`Ctrl+Z` 撤销，`Ctrl+Y` 重做，`Ctrl+R` 保参重读当前 OBJ。`Ctrl+Shift+S` 另存 `.shape.json`，`Ctrl+O` 对当前 OBJ 载入预设。**关闭不自动保存**。预设仅含版本、源文件指纹和参数，不含几何、源路径、工作包和镜头。必须另存原始 OBJ，文件任意字节变化都会导致预设不匹配。不会写回 OBJ 或原角色工作包。

开发环境：在仓库根 `models/DreamStudio/02-Hairless.obj` 单独存放本机模型。Debug、Release 构建时仅在输出目录缺少该文件时补齐 `models/02-Hairless.obj`，不覆盖已有副本。F5 或直接运行 EXE 时不要传旧工作包路径。发布目录需要单独安装模型，`dotnet publish` 不打包本机文件。

### 原工作台只读入口（Windows x64 已回归）

使用脚本选项 `-Workbench -ReadOnly` 保持原只读场景。两种工作台脚本模式优先取 Release 程序旁 `models/02-Hairless.obj`，未安装时尝试 `.tmp/DreamStudio/mesh-review/result/02-Hairless.obj`；可用 `-Path` 指定自己的单个本地 OBJ。模型不随程序分发。

包含 M7 的版本使用 `--studio-mesh <一个本机 OBJ 路径>`，与 `--mesh` 独立检查窗口区分。复用 `StudioWindow` 原有场景与石膏材质，不需要 Python、FBX 转换器或角色工作包。只预览静态三角网格；无动画、换装、形体编辑或保存。模型按最大跨度归一化、最低绘制点贴地，不表示实测身高。

窗口内拖动旋转、滚轮缩放，用视角菜单切换正面、侧面、背面或回全身；场景页调地面网格、坐标轴和主光，`F6` 折叠面板，`Ctrl+R` 重读同一文件。要检查三角形编号仍用 `--mesh`。未含 M7 的旧版可能忽略新参数进入编辑模式，请勿直接用于验证新入口。
