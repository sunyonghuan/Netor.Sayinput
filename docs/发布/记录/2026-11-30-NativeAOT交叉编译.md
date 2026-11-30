# Native AOT 交叉编译打通（2026-11-30）

## 1. 背景

原发布脚本在平台检查处直接拒绝跨系统 RID：

> 当前系统是 windows，无法构建 linux-x64 的 Native AOT 产物（跨系统原生编译不受支持）。请在对应系统上执行同一条命令。

该判断的前提是错的。`E:\Netor.me\Madorin\Netor.Madorin.Ai.Runtime` 的 CLI 已用 `PublishAotCross.Tools` 在 Windows 上产出 linux 与 macOS 产物并经真实测试验证。本次按同一套配置接入本仓，并做了实测。

## 2. 参考配置

| 位置 | 内容 |
| --- | --- |
| `Directory.Build.targets` | 条件 `'$(UsePublishAotCross)' == 'true'` 时引入 `PublishAotCross.Tools` |
| `usePublishAotCross` 条件 | 不写 `RuntimeIdentifier`，否则 restore 阶段取不到包 |
| 宿主 vs 交叉 | `AotPreferCustom=false` 当 `$(RuntimeIdentifier) == $(NETCoreSdkPortableRuntimeIdentifier)` |
| linux 默认 | `GlibcVersion=2.35`（glibc 且非 musl） |
| osx | `AddMacOSCrossSwiftLibraries` 补 14 个 Swift overlay 链接参数 |
| 发布调用 | `dotnet publish ... -p:UsePublishAotCross=true` |

工具链版本（`PublishAotCross.Tools 1.0.2.13` 依赖）：Zig 0.17.0.1、LLD 23.1.3.13、XWin 0.10.0.13、MacOSX.SDK 26.1.13。本机 NuGet 缓存已齐。

## 3. 改动

| 文件 | 改动 |
| --- | --- |
| `src/Directory.Build.targets` | 新增，承载交叉工具链引入、`AotPreferCustom`、`GlibcVersion`、Swift overlay |
| `src/Directory.Packages.props` | 新增 `<PackageVersion Include="PublishAotCross.Tools" Version="1.0.2.13" />` |
| `scripts/release.ps1` | 默认平台改为三平台；删除宿主 RID 硬拒绝；新增 `Assert-TargetBinary`；AOT 断言补 `libhostfxr`/`libcoreclr`；`-Final` 模型改硬链接；主程序与模型分包 |

提交：`3ed1043`（配置接入）、`2d58561`（Mach-O 判定修复）、`202801d`（模型拆包）。

## 4. 实测：单 RID 交叉编译

命令（工作目录为仓库根）：

```bat
dotnet publish src\Netor.Sayinput.Desktop\Netor.Sayinput.Desktop.csproj ^
  -c Release -r linux-x64 --self-contained true ^
  -p:PublishAot=true -p:PlatformTarget=AnyCPU -p:UsePublishAotCross=true ^
  -p:TreatWarningsAsErrors=false -p:TrimmerSingleWarn=false ^
  -p:DebugType=none -p:DebugSymbols=false -o .tmp\cross-linux-x64
```

环境：Windows 10.0.26100 x64、dotnet 10.0.404。

| RID | 文件头 | 主程序 | 判定 |
| --- | --- | --- | --- |
| `linux-x64` | `7F 45 4C 46 02 01 01 00 ... 02 00 3E 00` | 40,951,208 B | ELF 64 LSB, machine 0x003E (x86_64), PIE |
| `linux-arm64` | ELF 64 | 41,533,024 B | machine 0x00B7 (aarch64) |
| `osx-arm64` | `CF FA ED FE 0C 00 00 01` | 94,317,960 B | Mach-O 64, cpuType 0x0100000C (arm64), filetype 2 (MH_EXECUTE) |

`file` 对 linux-x64 的描述：

```text
ELF 64-bit LSB executable, x86-64, version 1 (SYSV), dynamically linked,
interpreter /lib64/ld-linux-x86-64.so.2, for GNU/Linux 2.0.0, BuildID[sha1]=eb944019..., stripped
```

osx-arm64 编译时 Zig 有两条非致命提示，不影响产物：

```text
warning: unable to open library directory "/usr/lib/swift": FileNotFound
warning: unable to open library directory ".../macosx.sdk/26.1.13/tools/.macosx-sdk/System/Library/PrivateFrameworks": FileNotFound
```

原生库清单完整（以 osx-arm64 为例）：`libAvaloniaNative.dylib`、`libHarfBuzzSharp.dylib`、`libonnxruntime.dylib`、`libsherpa-onnx-c-api.dylib`、`libSkiaSharp.dylib`、`terms.txt`。

## 5. 实测：linux-x64 在真实 Linux 上运行

把产物复制到 WSL Ubuntu 的 ext4 路径后执行（避免 9p 挂载干扰）：

| 检查 | 结果 |
| --- | --- |
| `file` | `ELF 64-bit LSB executable, x86-64 ... stripped` |
| `ldd` | 仅依赖 `linux-vdso`、`libm.so.6`、`libc.so.6`、`ld-linux-x86-64.so.2` |
| `ldd libsherpa-onnx-c-api.so \| grep -c "not found"` | 0 |
| `ldd libonnxruntime.so \| grep -c "not found"` | 0 |
| `--list-inference-devices Vulkan` | 退出码 0，`ggml_vulkan: No devices found.`（WSL 无 GPU，正常） |
| `--list-inference-devices Cuda` | 退出码 0 |
| `--list-inference-devices Bogus` | 退出码 1（参数校验正常） |
| 直接启动 GUI | 到 Avalonia X11 初始化时因 WSL 缺 `libICE.so.6` 终止，属环境缺库，不是产物问题 |

glibc 版本：Ubuntu 2.39，高于交叉编译设定的 2.35 下限，符合预期。

**未验证**：GUI 完整启动、录音、ASR、播报（需要 X11 桌面与音频设备，WSL 当前无 sudo 权限安装依赖）。

## 6. 实测：发布脚本三平台链路

命令：

```bat
release.cmd -NoPush -Version 0.1.1-preview.1 -Note "Native AOT 交叉编译支持三平台"
```

结果：

| RID | 本项目源码警告 | 第三方警告 | 主程序 | 断言 |
| --- | --- | --- | --- | --- |
| `win-x64` | 0 | 7 | PE，39.2 MB | 通过 |
| `linux-x64` | 0 | 7 | ELF x86-64，39.0 MB | 通过 |
| `osx-arm64` | 0 | 7 | Mach-O arm64，89.9 MB | 通过 |

裁剪后体积：win-x64 665.8 MB、linux-x64 720.9 MB、osx-arm64 146.6 MB。

## 7. 实测：正式版打包

| 包 | 大小 | 耗时 |
| --- | --- | --- |
| `Netor.Sayinput-<版本>-win-x64.zip` | 287.0 MB | 9.6 秒 |
| `Netor.Sayinput-<版本>-linux-x64.zip` | 306.4 MB | — |
| `Netor.Sayinput-<版本>-osx-arm64.zip` | 38.2 MB | — |
| `Netor.Sayinput-<版本>-models.zip` | 1595.8 MB | 34.8 秒 |

三平台主程序包合计压缩耗时 22.8 秒。全部远低于 GitHub 单附件 2 GiB 上限。

## 8. 踩过的坑

### 8.1 PowerShell 大十六进制字面量

`0xFEEDFACF` 超过 `Int32.MaxValue`，PowerShell 按有符号 Int32 解析为 `-17958193`；`[BitConverter]::ToUInt32` 返回 `4277009103`，两者比较为 false，导致 osx-arm64 产物被误判为「不是 Mach-O」。

修复：一律逐字节比较文件头（`CF FA ED FE`、`CA FE BA BE`），不碰大十六进制字面量。

### 8.2 junction 与 Compress-Archive

`Compress-Archive` 会跟随 junction。预览版模型是 junction，直接加压会把仓库模型整个打进去；即便 `-Final` 真实拷贝，1.6 GB × 平台数也不合理。

修复：`-Final` 用 `Copy-TreeHardlink` 把模型挂成硬链接真实目录（25 个文件、1.65 GB、0 秒、非 reparse point），打包前再用 `Test-Junction` 拦截。

### 8.3 单包逼近 2 GiB

`0.1.0` 的单 zip 为 1912.6 MB，占上限 93.4%。三平台各背一份模型必然超限。

修复：模型拆为一份全平台通用包，主程序包不再含模型。

## 9. 未完成项

| 项 | 状态 |
| --- | --- |
| `linux-arm64` 真实运行验证 | 未做，只有格式校验 |
| `osx-arm64` 真实运行验证 | 未做，只有格式校验 |
| `osx-x64` 交叉编译 | 未尝试（`PublishAotCross.Tools` 有 osx-x64 的 Zig 工具链，理论上可行） |
| `linux-musl-x64` | 未尝试 |
| GUI 完整功能验证（三平台） | 未做 |
| 正式版 `-Final` 全链路复跑 | 本次只用 `-NoPush` 验证；打包段单独验证过，未真推 tag 与 Release |

## 10. 复现命令

```bat
:: 单平台交叉编译
release.cmd -Platform linux-x64 -NoPush

:: 三平台预览
release.cmd -Note "本版说明"

:: 正式版
release.cmd -Final
```
