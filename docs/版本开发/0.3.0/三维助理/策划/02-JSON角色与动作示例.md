# 02 · JSON 角色与动作示例

> 当前初始状态以[DS-02](./06-成年女性素模与三维工作台.md)为准：基础人台无穿戴，涉及衣装的示例须先选件或装入已有搭配。

**第一阶段只读写本地 UTF-8 JSON。** DreamStudio 以 `AppContext.BaseDirectory` 为基准，在启动时自动加载 `data/studio.json` 完整工作包。内置只读基础模型与默认包可独立使用；只在用户明确保存后写工作文件。字段为独立工具的设计示例，启动和恢复规则见[第一阶段策划](./00-DreamStudio第一阶段策划.md)。

## 1. 数据和程序各管什么

| 由 JSON 决定 | 由预览程序提供 |
| --- | --- |
| 角色 ID、基础体型与脸型比例、默认搭配 | 通用骨架模板、面部曲面、左右挂点和未选装时的完整基础造型 |
| 部件 ID、占用槽位、形状类型、颜色和尺寸 | 受支持的曲面、扫掠、饰件生成器，挂点绑定、蒙皮、遮挡和材料计算 |
| 套装中有哪些件、动作通道及时间采样值 | 组合校验、曲线采样、姿态混合、衣物跟随、渲染和错误提示 |

同一种袖型可以仅改 JSON 的宽度、颜色和左右槽位；新造型若需要已有生成器不支持的几何算法，仍需扩展程序。JSON 不执行 JS、C# 或任意表达式。

**JSON 保留角色语义。** `shape` 选择 C# 建模算法，`slots` 表示装备位置，`tracks` 定义动作权重。预览程序把生成的顶点、法线、顶点色和索引交给 Arc `BufferGeometry`；`wave` 由程序映射到肩、腕和手指姿态，`smile` 映射到面部变形。它们不是 Arc 自动识别的动作名。不要把 Arc 类型名、场景节点实例或 GPU 资源写入文件。

在[预览方案](./03-独立预览与验收方案.md)中，只有选件、形状或尺寸改变时才需要重建相应部件；调整动作关键点不重建整个人物。首阶段沿用下方 JSON 示例，不因引入三维视口另设模型格式。

## 2. 单文件示例

以下是一份自洽的**最小数据样例**，用两个同骨架、不同头身与脸形的角色说明切换。`q-v1` 代表拟议的基础模板，兼容历史包，提供人体、头脸、手足和关节。未列出的穿戴槽位为空。数字为演示参数，不是版本1模型的完整导出，仅演示已选穿搭的旧包兼容场景。

```json
{
  "schemaVersion": 1,
  "rig": "q-v1",
  "startCharacter": "jiangxue",
  "characters": [
    {
      "id": "jiangxue",
      "name": "绛雪",
      "body": { "headScale": 1.12, "faceWidth": 1.0 },
      "wear": ["pin-camellia-l", "wide-l", "wide-r", "red-top", "red-skirt"]
    },
    {
      "id": "xiaoyue",
      "name": "小月（比例样例）",
      "body": { "headScale": 1.02, "faceWidth": 0.93 },
      "wear": ["pin-jade-l", "slim-l", "slim-r", "moon-dress"]
    }
  ],
  "parts": [
    { "id": "pin-camellia-l", "slots": ["head.pin.L"], "shape": "camellia", "color": "#DD4146" },
    { "id": "pin-jade-l", "slots": ["head.pin.L"], "shape": "jadePin", "color": "#3EAAA0" },
    { "id": "wide-l", "slots": ["arm.sleeve.L"], "shape": "sleeve", "width": 0.62, "color": "#FFF6D9" },
    { "id": "wide-r", "slots": ["arm.sleeve.R"], "shape": "sleeve", "width": 0.62, "color": "#FFF6D9" },
    { "id": "slim-l", "slots": ["arm.sleeve.L"], "shape": "sleeve", "width": 0.32, "color": "#B4E9DB" },
    { "id": "slim-r", "slots": ["arm.sleeve.R"], "shape": "sleeve", "width": 0.32, "color": "#B4E9DB" },
    { "id": "red-top", "slots": ["upper.body"], "shape": "bodice", "color": "#FFF6D9" },
    { "id": "red-skirt", "slots": ["lower.body"], "shape": "pleatedSkirt", "pleats": 12, "color": "#A31E37" },
    { "id": "moon-dress", "slots": ["upper.body", "lower.body"], "shape": "dress", "color": "#DFEBFA" }
  ],
  "outfits": [
    { "id": "moon", "wear": ["moon-dress", "slim-l", "slim-r"] }
  ],
  "clips": [
    {
      "id": "wave",
      "durationMs": 2460,
      "tracks": [
        { "channel": "wave", "keys": [[0, 0], [810, 1], [1500, 0.6], [2460, 0]] },
        { "channel": "smile", "keys": [[0, 0], [810, 0.65], [2460, 0]] }
      ]
    }
  ]
}
```

## 3. 读这份数据时应得到什么

| 只改变一项 | 预期结果 |
| --- | --- |
| 将绛雪 `wear` 中的 `wide-l` 换成 `slim-l` | 左袖变窄、变为浅绿，右袖仍为原来的广袖；肩腕和手势不变 |
| 把 `pin-camellia-l` 换成 `pin-jade-l` | 同侧山茶钗换为玉钗，发型、衣裙、动作不动 |
| 将 `red-skirt.pleats` 从 12 改成 8 | 褶数改变，版型轮廓可辨，腰线和上装不动 |
| 试穿 `moon` 套装 | 连衣裙取代 `red-top` 和 `red-skirt`，两袖改窄，发钗保留。用整套清单计算最终占用，不能逐件加载产生半套 |
| 把 `startCharacter` 改为 `xiaoyue` 后重新打开 | 头身和脸宽变化，加载小月默认搭配；可再次选择 `wave`，不是只换一套颜色 |
| 将 `smile` 在 810 毫秒处的值改为 0.2 | 固定同一时刻比较，笑意减弱，挥袖幅度不变 |

`characters[].wear` 是完整的默认选件清单，未选穿戴槽位为空；`outfits[].wear` 是局部替换清单，保留未涉及的槽位。部件的 `slots` 是唯一的占用依据，不从 ID 后缀推断左右。多槽拆卸、成对替换和撤销遵循[换装规则](./01-部位分类与换装规则.md)。

## 4. 约束与失败行为（评审建议）

这里的 `body` 仅演示两个比例，完整可调部位以[00 模型参数](./00-DreamStudio第一阶段策划.md)为准。`clips` 的编辑与播放见[04 动画与时间轴](./04-动画与时间轴.md)。工作包与预览状态的分界、校验及失败约定见[05 数据契约](./05-DreamStudio工作台架构与契约.md)。

- `schemaVersion` 本例为整数 1。`rig` 作用于整份文件，首期只试同一模板。各集合内 ID 唯一，区分大小写；`startCharacter` 必须存在。`wear` 只能引用已定义部件，不能嵌套套装；一份清单内不得重复占位。
- `shape` 只接受已支持的种类和槽位组合。颜色为 sRGB `#RRGGBB`；尺寸和比例为有限正数，褶数为受限正整数。比例以模板为 1，宽度按模型单位。沿用版本1的 +Y 向上、+Z 朝观者；槽位提供局部挂点，左右按角色自身。上线前由架构师确认各参数与网格复杂度上限。
- 每条 `keys` 为 `[毫秒, 值]` 序列，时间从 0 严格递增到 `durationMs`，同一动作不重复通道。示例的 `wave`、`smile` 为 0 到 1 的权重，首尾归零，中间先线性插值。口型可另列 `jaw`、`spread`、`round`、`press` 轨道；呼吸、眨眼、布料惯性由同一时钟叠加，不存逐帧顶点。
- 文件版本不支持、语法不完整、重复键、未知槽位或通道、缺引用、参数越界或绑定失败均拒绝整次变更。错误应标明文件、部件和字段，例如 `characters[0].wear[1]` 引用了不存在的袖子。首次加载外部包失败时使用内置默认包并提示原因与重试入口；运行中重载失败保留上一份可用画面、编辑历史和播放位置，不能悄悄装一半。
- C# 验证时建议使用 `System.Text.Json` 源生成。根类型、集合、嵌套和实际使用的具体类型显式登记到 `JsonSerializerContext`，读写传入生成的 `JsonTypeInfo` 或上下文。避免反射扫描和动态生成代码。后续分别验证往返一致性、坏数据和 Native AOT 实机加载，不压制裁剪警告。

## 5. 二进制仅留说明

首阶段不实现 GLB、glTF、FBX、VRM、二进制缓存、二进制模型导入导出、转换器、二进制加载接口或嵌在 JSON 中的 Base64 模型。参数在内存中生成顶点并交给 GPU，不产生另一份模型文件。未来如确有复杂造型或加载成本问题，再评估保持角色 ID、槽位和动作语义不变、替换几何来源的方案。当前不加占位字段或格式依赖。

下一篇：[独立预览与验收方案](./03-独立预览与验收方案.md)。
