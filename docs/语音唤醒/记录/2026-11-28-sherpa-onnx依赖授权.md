# 2026-11-28 sherpa-onnx 依赖授权

## 范围

只记录 WAKE-04 / T2.11 新增 NuGet 的授权。本轮不改 csproj，不写 `IWakeWordSpotter`，不跑编译。

## 环境

- 日期：2026-11-28
- 系统：Windows 10.0.26100 x64
- 仓库：`E:\Netor.me\Netor.Sayinput`
- 基线提交：`8759013`（T2.8）。WAKE-03 代码在工作区，尚未提交
- 授权来源：用户本轮明确回复「获取授权」

## 授权内容

| 项 | 决定 |
| --- | --- |
| 包 | `org.k2fsa.sherpa.onnx` |
| 版本 | **1.13.8**，与 2026-11-27 Python 实测所用 `sherpa_onnx` 1.13.8 对齐 |
| 引用位置 | 仅 `src/Netor.Sayinput.Infrastructure/Netor.Sayinput.Infrastructure.csproj` |
| 传递依赖 | 由该包按 RID 带入的 `org.k2fsa.sherpa.onnx.runtime.*` 允许随主包进入，不单独手写引用 |
| 不授权 | 2.0.x、其他语音库、改模型文件、在实现完成前于组合根注册 |

NuGet 查询到主包最新版为 2.0.3。2.0.x 与已实测行为不一定相同，本次不授权升级。许可证正文本轮未重新拉取，引入前仍要核对包内许可证。

## 仍未授权成「已通过」的事项

| 项 | 状态 |
| --- | --- |
| Native AOT 兼容 | 未验证。验证失败必须降级为仅 PTT，不得写成通过 |
| 五 RID 原生库是否随包齐备 | 未验证 |
| `IWakeWordSpotter` 实现 | 未开始 |
| KeywordSpotter 加载与命中 | 未执行 |

## 下一步

按 04 §2.2.1 在 Infrastructure 实现 `IWakeWordSpotter`。加载失败返回不可用并降级，不阻塞启动。单元测试与集成命中仍后置。
