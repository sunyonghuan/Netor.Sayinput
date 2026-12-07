# 日志、配置与 JSON

> 目标：日志可读可检索、配置键稳定、JSON 全部走源生成。这三项任一松动都会在 AOT 或排障时爆掉。

## 1. 日志

| 项 | 规则 |
| --- | --- |
| 抽象 | `Microsoft.Extensions.Logging`，不引入第三方日志框架 |
| 注入 | 构造函数注入 `ILogger<T>` |
| 结构化 | `_logger.LogInformation("注入完成 {Chars} 字", count)`，不用字符串拼接 |
| 位置 | 用户数据目录 `logs/` 下的滚动文件 |
| 敏感信息 | 不记 API Key、音频内容、带用户名的完整路径 |

| 级别 | 用在哪 |
| --- | --- |
| `Trace` | 逐帧指标、音频块（默认关闭） |
| `Debug` | 状态转移、参数变化、按钮触发 |
| `Information` | 启动、保存成功、供应商切换、模型加载完成 |
| `Warning` | 降级：注入失败改复制、模型缺失但可继续、回退原文 |
| `Error` | 用户可见的失败 |
| `Critical` | 启动失败、必需组件缺失 |

禁止：`Console.WriteLine`、`Debug.WriteLine`、空 `catch` 后不记日志。

## 2. 配置

| 项 | 规则 |
| --- | --- |
| 文件 | 用户数据目录下 `config.json` |
| 写入 | 原子写（临时文件 + 替换），不直接覆盖 |
| 读取 | 缺失或损坏时用默认值并记 `Warning`，不抛 |
| 校验范围 | 每个字段有 `min/max` 或枚举白名单，越界纠正为边界值并记 `Debug` |
| 未知字段 | 保留原样（前向兼容），不报错 |
| 迁移 | 版本号变更时走迁移器，一次迁移一步并记日志 |

配置键命名：`分段.含义`（`ptt.prerollMs`、`ui.overlaySizePx`、`speech.apiKey`）。新增键必须：

1. 在 `docs/项目总纲/策划/07-数据与配置规范.md` 登记。
2. 在 `OptionsCoverageTests` 覆盖的选项类型里加属性。
3. 在设置页加对应 `SettingRow`（每个配置键必须有界面入口）。

## 3. JSON 序列化（AOT 硬要求）

| 规则 | 说明 |
| --- | --- |
| 必须用源生成 | `[JsonSerializable(typeof(T))]` 上下文 + `JsonTypeInfo` 参数 |
| 禁止裸调用 | `JsonSerializer.Serialize(obj)` / `Deserialize<T>(json)` 无上下文一律禁止 |
| 嵌套类型 | 逐层登记；集合根类型用 `typeof(List<T>)` 单独登记 |
| 多态 | 用 `[JsonDerivedType]` 显式登记，不靠运行时类型推断 |
| 转换器 | 自定义转换器同样需要在上下文里可达 |
| 格式 | 不改既有键名与大小写策略，`PropertyNameCaseInsensitive` 按既有约定 |

```csharp
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = false)]
[JsonSerializable(typeof(HistoryRecord))]
public partial class HistoryJsonContext : JsonSerializerContext { }
```

调用：

```csharp
var record = JsonSerializer.Deserialize(json, HistoryJsonContext.Default.HistoryRecord);
```

不允许用 `JsonSerializerOptions` 代替上下文；那不是源生成路径。

### 3.1 现有上下文（新增类型往这里登记）

| 上下文 | 位置 | 管什么 |
| --- | --- | --- |
| `AppOptionsJsonContext` | `Domain/Models` | `config.json` 全部选项 |
| `SpeechPayloadJsonContext` | `Domain/Speech` | 语音供应商帧负载 |
| `ProviderJsonContext` | `Infrastructure/Providers` | 供应商 manifest |
| `HotwordStoreJsonContext` | `Infrastructure/Hotwords` | 热词表 |
| `ReminderStoreJsonContext` | `Infrastructure/Reminders` | 提醒数据 |
| `TtsJson` | `Infrastructure/Speech` | TTS 请求 / 响应 |
| `PlatformJsonContext` | `Infrastructure/Platform/Update` | 更新检查 |
| `HistoryJsonContext` | `Desktop/History` | 历史记录（界面侧唯一一个） |
| `EchoCommandJsonContext` | `Providers.Echo` | 适配子进程命令行回显 |


## 4. 新增 JSON 类型的检查单

1. 类型是否 public 且有无参构造（或转换器）？
2. 是否在对应 `JsonSerializerContext` 上加了 `[JsonSerializable]`？
3. 集合根是否单独登记？
4. 是否有多态字段需要 `[JsonDerivedType]`？
5. 是否补了往返序列化测试？
6. 是否在 AOT 发布后跑过一次真实读写？

## 5. 用户数据目录

| 项 | 规则 |
| --- | --- |
| 默认位置 | `%LOCALAPPDATA%/Sayinput`，Linux `~/.local/share/Sayinput` |
| 覆盖 | 环境变量 `SAYINPUT_USER_DATA`，只作用于本进程 |
| 结构 | `config.json`、`logs/`、`history/`、`audio/` |
| 路径解析 | `UserDataLocation.Resolve`，空白值回默认 |

## 6. 禁止项

| 禁止 | 原因 |
| --- | --- |
| 在日志里写 API Key | 泄密 |
| 用 `Console.WriteLine` 输出诊断 | 发行版无控制台 |
| 直接覆盖写 `config.json` | 崩溃会留半截文件 |
| 无上下文 `JsonSerializer` 调用 | AOT 运行期抛 `NotSupportedException` |
| 用 `IL2026`/`IL3050` 压制代替修复 | 明令禁止 |
| 新增配置键不加界面入口 | 用户在设置里看不到 |

## 7. 相关代码

`Desktop/History/HistoryJsonContext.cs`、`Desktop/Shell/UserDataLocation.cs`、`src/tests/Netor.Sayinput.Architecture.Tests/OptionsCoverageTests.cs`、`docs/项目总纲/策划/07-数据与配置规范.md`。
