# 发布

把当前代码打成可运行程序，记录本版功能，推送到 GitHub；正式版再打 tag 与 Release。

## 文档清单

| 文档 | 内容 |
| --- | --- |
| [策划/发布流程.md](策划/发布流程.md) | 版本号规则、命令参数、发布步骤与产物布局 |
| [执行/发布步骤.md](执行/发布步骤.md) | 一次发布要做的有序步骤 |
| [记录/版本记录.md](记录/版本记录.md) | 每个版本的功能与改动（脚本自动追加） |
| [记录/2026-11-30-发布链路打通.md](记录/2026-11-30-发布链路打通.md) | 首次成功发布的实测结果、修掉的脚本缺陷、产物大小与未完成项 |

## 一句话用法

```bat
release.cmd                      :: 递增预览号，出 win-x64 可运行程序并推送代码
release.cmd -Note "修复首字丢失"
release.cmd -Final               :: 把预览号收成正式版，打 tag 并建 GitHub Release
```

## 维护约定

- 版本号唯一真源是 `src/Directory.Build.props` 的 `<Version>`，由脚本改写，不手工改。
- `releases/` 为产物目录，不入库；版本记录同时写进 `记录/版本记录.md` 以便入库追溯。
- publish 会放宽 `TreatWarningsAsErrors`（LLamaSharp 第三方警告会让 AOT 失败），但 `Assert-OwnWarnings` 会单独校验本仓源码零警告。