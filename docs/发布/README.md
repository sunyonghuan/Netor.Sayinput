# 发布

把当前代码打成可运行程序，记录本版功能，推送到 GitHub；正式版再打 tag 与 Release。

| 文档 | 内容 |
| --- | --- |
| [策划/发布流程.md](策划/发布流程.md) | 版本号规则、命令参数、发布步骤与产物布局 |
| [策划/02-发行分卷.md](策划/02-发行分卷.md) | 本地 / 无 CUDA / 线上三卷的分工、白名单、首启种子与风险 |
| [执行/发布步骤.md](执行/发布步骤.md) | 一次发布要做的有序步骤 |
| [记录/版本记录.md](记录/版本记录.md) | 每个版本的功能与改动（脚本自动追加） |
| [记录/2026-12-07-发行分卷真机验证.md](记录/2026-12-07-发行分卷真机验证.md) | 三卷真实打包体积、解压启动结果与两个首启崩溃的修法 |
| [记录/2026-12-07-发行分卷落地.md](记录/2026-12-07-发行分卷落地.md) | 三卷改造的改动清单、验证结果与未实测项 |
| [记录/2026-12-07-Linux用户机更新0.1.8.md](记录/2026-12-07-Linux用户机更新0.1.8.md) | 正式版 0.1.8 更新到用户 Linux 机：差异判定、上传校验、停进程替换与重启验证 |
| [记录/2026-11-30-正式版0.1.0发布验证.md](记录/2026-11-30-正式版0.1.0发布验证.md) | 正式版 0.1.0 的压缩率、附件上传、实跑验证与附件上限风险 |
| [记录/2026-11-30-NativeAOT交叉编译.md](记录/2026-11-30-NativeAOT交叉编译.md) | 取消跨系统限制：PublishAotCross.Tools 实测、三平台产物格式校验、linux-x64 实跑、模型拆包 |
| [记录/2026-11-30-应用名与图标.md](记录/2026-11-30-应用名与图标.md) | 产物名改为 Sayinput、图标候选与接入方式、验证结果 |
| [记录/2026-11-30-正式版0.1.2五平台发布.md](记录/2026-11-30-正式版0.1.2五平台发布.md) | 模型包内容寻址独立 Release、zip Unix 权限位修复的实测结果 |

## 一句话用法

```bat
release.cmd                      :: 递增预览号，出 win-x64/linux-x64/osx-arm64 可运行程序并推送代码
release.cmd -Note "修复首字丢失"
release.cmd -Platform win-x64    :: 只发一个平台
release.cmd -Editions online     :: 只出线上卷（不带本地推理运行时）
release.cmd -Package -NoPush     :: 只出程序包，不打 tag、不建 Release（预览期验证打包）
release.cmd -Editions online     :: 只出线上卷（不带本地推理运行时）
release.cmd -Final -Platform all -Version 0.1.2   :: 收成正式版，打 tag 并建 GitHub Release
```

## 分卷

同一份 AOT 二进制，按打包内容出多卷，靠文件名后缀区分（详见 [策划/02-发行分卷.md](策划/02-发行分卷.md)）：

| 后缀 | 内容 | win-x64 实测 |
| --- | --- | --- |
| `-local` | 带 `runtimes/` 全部后端（含 CUDA） | 294.1 MB |
| `-local-nocuda` | 去掉 `cuda12`，自动落 Vulkan/CPU（仅 win/linux x64） | 62.8 MB |
| `-online` | 不带 `runtimes/`，自带 VAD、提示词、唤醒模型 | 44.2 MB |

每卷带一份 `edition.json` 作为首启配置种子；用户已有 `config.json` 则不受影响。

## 维护约定

- 版本号唯一真源是 `src/Directory.Build.props` 的 `<Version>`，由脚本改写，不手工改。
- `releases/` 为产物目录，不入库；版本记录同时写进 `记录/版本记录.md` 以便入库追溯。
- publish 会放宽 `TreatWarningsAsErrors`（LLamaSharp 第三方警告会让 AOT 失败），但 `Assert-OwnWarnings` 会单独校验本仓源码零警告。
- 跨平台不再是限制：宿主 RID 用本机工具链，其余 RID 用 `PublishAotCross.Tools` 交叉编译，由 `Assert-TargetBinary` 按文件头校验格式与架构。交叉产物不能在本机运行。

## 已知风险
- GitHub 单个 Release 附件有 2 GiB 硬限制。`models/` 与 `kws-model/` 共约 3.3 GB，压缩后近 3.2 GB，**已超限**，所以模型不进入仓库也不作为 Release 资产（`0.1.6` 起）。主程序包全部在 2 GiB 以内。
- 模型需自备（**仅本地卷**）：`-local` / `-local-nocuda` 解压后要把 `models/` 与 `kws-model/` 放到与可执行体同级目录。`-online` 已自带 VAD、提示词与唤醒模型，不需要另放。发布脚本仍把仓库模型以 junction 挂到本地发布目录，仅供本机运行调试。
- `models/` 已列入 `.gitignore`；若被误加进暂存区，push 会因单文件超 100 MB 被 GitHub 拒。
- 交叉产物目前只对 `linux-x64` 做过真实运行验证；`linux-arm64`、`osx-x64`、`osx-arm64` 仅校验了文件头格式与原生库清单。
- Unix 执行权限已在打包流程内写入（`0.1.2` 起，见 `记录/2026-11-30-正式版0.1.2五平台发布.md` §5.1）；第三方解压工具丢权限时仍以包内 `chmod +x` 提示兜底。
- `版本记录.md` 的 `last-release` 标记本轮未自动推进，靠手工修正；未修好前每次发布后须核对标记是否已前移。
- 用户首次安装的下载量（win-x64 实测）：线上卷 44.2 MB，无 CUDA 本地卷 62.8 MB，完整本地卷 294.1 MB。
- 三卷已在 win-x64 真实打包并解压启动验证（见 `记录/2026-12-07-发行分卷真机验证.md`）。`linux-x64` 未重新打包，其体积仍是推算。
- 验证线上卷必须用 `SAYINPUT_USER_DATA` 指向空目录，否则既有 `config.json` 会盖住种子。
- 本机 `-local` 卷后端落 Vulkan 而非 CUDA（两张 N 卡在场），`0.1.7` 时期同样如此，属既有行为，与分卷无关，待单独排查。