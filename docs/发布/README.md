# 发布

把当前代码打成可运行程序，记录本版功能，推送到 GitHub；正式版再打 tag 与 Release。

## 文档清单

| 文档 | 内容 |
| --- | --- |
| [策划/发布流程.md](策划/发布流程.md) | 版本号规则、命令参数、发布步骤与产物布局 |
| [执行/发布步骤.md](执行/发布步骤.md) | 一次发布要做的有序步骤 |
| [记录/版本记录.md](记录/版本记录.md) | 每个版本的功能与改动（脚本自动追加） |
| [记录/2026-11-30-发布链路打通.md](记录/2026-11-30-发布链路打通.md) | 首次成功发布的实测结果、修掉的脚本缺陷、产物大小与未完成项 |
| [记录/2026-11-30-正式版0.1.0发布验证.md](记录/2026-11-30-正式版0.1.0发布验证.md) | 正式版 0.1.0 的压缩率、附件上传、实跑验证与附件上限风险 |
| [记录/2026-11-30-NativeAOT交叉编译.md](记录/2026-11-30-NativeAOT交叉编译.md) | 取消跨系统限制：PublishAotCross.Tools 实测、三平台产物格式校验、linux-x64 实跑、模型拆包 |
| [记录/2026-11-30-正式版0.1.1五平台发布.md](记录/2026-11-30-正式版0.1.1五平台发布.md) | 五平台一次正式发布：产物尺寸、上传耗时、zip 执行权限缺陷、未验证项 |

## 一句话用法

```bat
release.cmd                      :: 递增预览号，出 win-x64/linux-x64/osx-arm64 可运行程序并推送代码
release.cmd -Note "修复首字丢失"
release.cmd -Platform win-x64    :: 只发一个平台
release.cmd -Platform all        :: 全部五个 RID（win-x64 / linux-x64 / linux-arm64 / osx-x64 / osx-arm64）
release.cmd -Final -Platform all -Version 0.1.1   :: 收成正式版，打 tag 并建 GitHub Release
```

## 维护约定

- 版本号唯一真源是 `src/Directory.Build.props` 的 `<Version>`，由脚本改写，不手工改。
- `releases/` 为产物目录，不入库；版本记录同时写进 `记录/版本记录.md` 以便入库追溯。
- publish 会放宽 `TreatWarningsAsErrors`（LLamaSharp 第三方警告会让 AOT 失败），但 `Assert-OwnWarnings` 会单独校验本仓源码零警告。
- 跨平台不再是限制：宿主 RID 用本机工具链，其余 RID 用 `PublishAotCross.Tools` 交叉编译，由 `Assert-TargetBinary` 按文件头校验格式与架构。交叉产物不能在本机运行。

## 已知风险
- GitHub 单个 Release 附件有 2 GiB 硬上限。`0.1.0` 的单包已占 93.4%，因此主程序与模型已拆成两类包：主程序包约 287～306 MB，模型包固定约 1626 MB（占上限 79.4%）。两者都不会超限，但模型再长到 2 GiB 时仍需换分发方式。
- 交叉产物目前只对 `linux-x64` 做过真实运行验证；`linux-arm64`、`osx-x64`、`osx-arm64` 仅校验了文件格式与原生库清单。
- **zip 不留 Unix 执行权限**：Linux 与 macOS 用户解压后须先 `chmod +x Netor.Sayinput.Desktop`，否则无法运行。尚未在包内提示，也未改为 `tar.gz`。