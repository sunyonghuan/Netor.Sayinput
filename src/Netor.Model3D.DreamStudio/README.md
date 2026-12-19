# Netor.Model3D.DreamStudio

独立 Windows 三维角色工作台 T-DS01。使用 .NET 10、Avalonia 12.1.6 和 TKCode.Arc.Graphics3D.Controls 1.3.0 的 `Viewport3D`。模型由 C# 按成年女性人台比例、挂点和部件生成，`q-v1` 仅作旧工作包的兼容标识，通过 Arc 的单一视口帧时钟更新。内置 2 位角色、34 件部件、3 套搭配和 5 个动作。

## 试用

启动 `releases/DreamStudio/win-x64/Netor.Model3D.DreamStudio.exe`，保留同目录的 3 个原生 DLL。使用便携包时先完整解压，再启动程序。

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
