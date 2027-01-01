# PEV LTS 3.0 规范（历史实现快照；非最高契约）

> **2027-01-01**：最高权威已改为 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md)。本文件保留为
> 3.0 实现快照与背景，其中“唯一权威”“Stencil 最终实现”“无条件 GO”以及旧 bundle/hash/版本口径
> 均已被独立审计取代或撤回；新承诺只看 Translator Contract。

日期：2026-12-31。适用：PEV.Core 3.0.0、PEV.Contracts 3.0.0（程序集版本仍 2.0.0，保持旧二进制绑定）、
PEV.Host.ADOFAI 3.0.0、PEV.Studio 3.0.0、manifest schema 2；7 个官方 `.event` 以 3.0.0 发行，但
manifest 的 `version` 保持 2.0.0，与已发布 2.1 事件数据同版，保证旧谱不需要重写版本号。

## 1. 最终分层

```text
 .event 包（7 个官方示例 + 社区包）
   │  只依赖 PEV.Contracts 的公开接口 / 需要时引用 PEV.Host.ADOFAI 的公开视图
   ▼
 PEV.Core  ── 运行时 LoadFrom ──►  PEV.Host.ADOFAI（在 PEV.Core 安装目录，随核心 ZIP）
 (= 微内核)                         (= 唯一知道 ADOFAI/Unity 具体类型的适配层)
   │                                      │
   └────────────► PEV.Contracts ◄─────────┘
                  稳定接口/值类型，不引用 Assembly-CSharp
```

- **PEV.Core**：只做游戏做不到的底盘——无损对象存储与 UID、包加载/SHA-256 信任/故障隔离、
  原生挂载/生命周期、编辑器事务与导出、最小相机/音频/控制仲裁、脚本沙箱。
  它**不再包含** `GameBridgeImpl`、`AudioHostImpl`、`CameraPassHost`、`GameSignalsHost`、
  `GameJudgmentHost`、`GameControlArbitratorHost`、`DecorationVisualHostImpl`、`OverlayHostImpl`、
  `AudioHost`、`ChartCompilerHost` 等具体游戏服务实现；只保留内部 `HostRuntimeGateway` 的转发口和
  批次接口。巡检命令：这些类型必须不在 `src/PEV.Core`（默认编译范围）里。
- **PEV.Host.ADOFAI**：所有 ADOFAI 原生类型、字段、Harmony 补丁、Unity 组件操作集中在这里。
  3.0.0 把原 Core 的 10 个旧服务实现文件整体迁入本层，并新增 `IAdofaiHost` 系列原生对象视图
  （装饰/粒子/文字/轨道/星球/控制器/时钟/相机/杂项）。它编译引用 `PEV.Core`/`PEV.Contracts` 但都被
  标记 `Private=false`；Core 只通过反射与 `InternalsVisibleTo` 加载它，不存在 Core→Host 的编译引用。
- **PEV.Contracts**：所有包共用的稳定值类型、接口、事件生命周期、存储、信任、Editor 接口。它继续
  不引用 `Assembly-CSharp`/Harmony/Jint；伪造的“游戏便捷接口”已经不再由 Core 实现，但仍作为
  Host 兼容服务保留（见 §4），不删除旧签名。
- **PEV.EventSDK**：可随包带走的可选辅助（颜色、UI、立方体等），不属于永久 ABI。

## 2. 修改责任表（哪些永不改，哪些随游戏改）

| 层/文件 | 更新频率 | 约束 |
|---|---|---|
| `PEV.Contracts` 已发布类型/成员/枚举值/ABI | **永不删除/改名/改签名**；只允许经评审的追加 | 由 `tools/check_contracts_abi.py` 对 v2.0.0 冻结基线检查（497 entries） |
| `.event` manifest schema 2、参数类型、UID/store 规则 | 永久稳定 | 不新增必填字段；版本号只作包版本 |
| `PEV.Core` 的存储/信任/生命周期/加载/处理器协议 | 仅严重缺陷可动，小步测试 | 不允许出现任何具体特效/事件业务词；purity 门禁 |
| `PEV.Host.ADOFAI` 的字段映射、私有访问、Harmony 补丁 | **随 ADOFAI 更新维护**，可以重写实现 | 旧公开类型/签名不可删；更新后跑隔离实机 |
| `PEV.Host.ADOFAI` 的新增能力 | 只**追加**公开视图/接口/成员，发现走已有 `TryGetExtension<T>` 或静态 Host 入口 | 不改旧成员；包需要时才引用 Host；不把新 API 塞回 Core/Contracts |
| 原生 `Native` 逃生口 | 永久开放 | 任何对象 view 都暴露真实 Unity/ADOFAI 组件；冷门能力可直接调用游戏/Unity，不设上限 |
| `.event` 包源码/资产 | 各包作者/版本管理 | 包之间、包与 Core 的边界不得跨权 |

“避免穷举陷阱”的裁决：**不做“穷举所有未来游戏 API 的单一契约”**。永久稳定的是 Core/生命周期
与兼容接口；原生对象以 `PEV.Host.ADOFAI` 的开放对象视图暴露，所有 view 都有 `Native` 获取真实
组件，新增能力以 Host 追加类型/接口而不是修改 Core/Contracts。旧事件二进制不会因新增 Host 能力
重写；只有 ADOFAI 把旧原生字段删除时，Host 映射表才需更新（对外旧名字保留）。

## 3. 事件包 manifest 与旧事件

- schema 仍为 2；`version` 保持 2.0.0（旧谱的 `v` 字段也是 2.0.0，核心按版本身份匹配；事件包在
  3.0.0 发行目录中重新构建但不升这个数据版本）。7 个官方包保留原事件/参数名；
  NoiseField 只**新增** `shape=Mask`, `maskTag`, `maskThreshold`，旧 `shape=Rect/Circle` 默认不变。
- 3.0 包不得在 `runtime/` 携带 `PEV.Host.ADOFAI.dll`（Host 由 PEV.Core 包的 `PEV.Core/PEV.Host.ADOFAI.dll`
  提供，`NativeModuleLoader` 将包内引用解析到唯一已安装 Host）。`runtime/` 只放模块自己的 DLL；
  所有 DLL 仍全部计入包的 AssemblySha256 与信任记录。
- 旧 2.0/2.1 事件包（不含 Host）在 3.0 Core 中继续可用：Core 安装 Host 并把七个服务属性转发给
  Host，因此旧包二进制、旧 EditorComment/装饰载体和旧 coercion 行为不变。
- **不兼容边界**：未发布的 v2.2 草稿曾把 Host 装进 `.event`；它不在任何发布版/tag 中，3.0 不加载。
  2.1 及更早的已发布事件包没有 Host，继续兼容。若手工分发过 v2.2 草稿，请用 3.0 重新打包替换。

## 4. 3.0 公开接口

- `ICoreServices`（`PEV.Contracts.Lifecycle`）签名完全不变；`Game/DecorationVisuals/CameraPasses/
  CameraArbitrator/Audio/Overlays/Controls` 在运行时由 Host 实现并绑定到 Core 安装包内的同一 Host。
- `PEV.Host.ADOFAI.IAdofaiHost`：`Decorations/Particles/Texts/Floors/Planets/Controller/Conductor/
  Camera/Misc/Tiles`；`AdofaiHost.Default` 为无 UID 绑定的静态入口，`AdofaiHost.For(ICoreServices)`
  使用 `ICoreServices.DecorationVisuals` 做 UID→对象定位（`ConditionalWeakTable` 缓存）。
- 原生 view 均公开真实组件（`Native`、`GameObject`、`Transform`、`SpriteRenderer`、`SpriteMask`、
  `ParticleSystem`、`ParticleSystemRenderer`、`Text`、`FloorRenderer`、`PlanetRenderer` 等）；
  `ISpriteMask`/`SpriteAlphaMask`/`blendMode`/全部 AddDecoration 字段在对应 view 可读写；任何遗漏
  成员可通过 `Native` 直接调用。`IParticleHost.SuppressRenderer` 租约按引用计数恢复原 enabled。
- 新能力扩展约定：在 `PEV.Host.ADOFAI` 追加接口 `INewCapability`（不要改旧接口）；Core 侧用既有
  `ICoreServices.TryGetExtension<INewCapability>` 或 `AdofaiHost.For(core)` 取；Core/Contracts 无需
  改。每个原生 view 的 `Native` 对 Unity/ADOFAI 开放，已经保证“接口未列”不等于“能力没有”。
- `HostBootstrap.InstallServices` 为无头测试安装七服务；`HostBootstrap.Install` 是 Core 的运行时
  服务安装；Core `Plugin.Load` 负责 `Assembly.LoadFrom` 与 `PatchAll(Core)`+`PatchAll(Host)`。

## 5. 存储裁决（主创最终拍板：唯一 `pev3:` 标签载体）

r150 的 `LevelEvent.Decode/Encode` 会丢弃未知 JSON 字段与未知顶层字段、`CopyDecoration` 只复制
单行、`EditorComment` 不随单装饰复制（`docs/V2.2-HOST-AUDIT.md`）。主创最终决定接受“未安装 PEV
的原版打开时可能看到 `tag`/`EditorComment` 中的原始数据”，以换取安装 PEV 时完整保真与
**原生字段零侵占**：

- **唯一统一载体**：`tag` 末尾空格分隔的 `pev3:<Base64Url>`；Base64Url 只含 `[A-Za-z0-9_-]`，
  无填充 `=`、无空格/引号/尖括号/换行，解码为紧凑 UTF-8 JSON。适用于全部四个 object/decoration
  家族：`AddDecoration`、`AddParticle`、`AddText`、`AddObject`（manifest 可选 `decoration.nativeType`
  声明，缺省 `AddDecoration`）。动作类事件继续使用 `EditorComment` `@PEV2 ...`，不动。
- **UI 与逻辑永远只看用户标签**：实时 `LevelEvent.data["tag"]` 只保留用户标签；写盘时在
  `LevelData.EncodeToDictionary` 后置阶段才追加 `pev3` 令牌，并还原实时行。因此 Inspector
  `PropertyControl_Text`、`scrDecoration.decorationTag`、装饰列表、`gameObject.name`、原生
  tags/filter、`IParamSnapshot.Tag` 均看到纯用户标签（空=空）。用户编辑/清空标签时，核心在
  下次写盘重新拼接令牌，不丢载荷。
- **`maskingTarget` 与 `decorationImage` 完全归还玩家**：新对象不再写 `pev2:`/`pev/<id>`；只用
  `.event` 内部资源的事件让 `decorationImage` 留空，原生图片路径只由用户填写。`tag` 令牌不含
  原生字段，故 `maskingTarget`、真实 `decorationImage` 往返绝不覆盖/清空。
- **旧格式只读迁移**：永久读取旧 `decorationImage: "pev/<id>"` + `maskingTarget: "pev2:<compact-json>"`；
  保存时自动迁移为 `pev3:` 标签（保留已有用户标签并追加），只清空精确匹配的虚拟标记与 `pev2:`
  载荷，绝不碰真实图片或用户 `maskingTarget`。旧 2.0/2.1 事件包通过 Host 兼容服务继续加载。
- **边界**：没有 PEV 时原版看到原始标签属于主创已接受行为；旧 `pev2:` 只读支持永久保留；未发布
  v2.2 草稿（包内带 Host）不兼容 3.0，需重新打包。`IParamSnapshot.Tag` 只给用户标签，不用作
  载荷来源。

## 6. 发布/验收门禁

1. 默认构建：Core、Host、Events、Studio 全 0 警告 0 错误；
2. Core 无头测试与 Python v2 套件全过；Contracts ABI 497 entries 全过；
3. 隔离副本实机：旧 2.0/2.1 事件包加载/编辑/保存/导出返回正常；3.0 Core 从自身目录加载 Host，
   NoiseField（不携带 Host）实机 alpha 轮廓/文字/反转/原生 SpriteMask 硬裁剪有截图证据；
4. 2026-12-31 已激活本机 Unity 6000.3.25f1 并 exit 0 重建 `noise-field.bundle`；Stencil 已写入
   bundle，`VisibleInsideMask`/`VisibleOutsideMask` 用原生圆形 SpriteMask 实机截图确认。NoiseField
   仍不放开 `blendMode`（自有 GPU 层未实现混合模式）。`MaskingType.Mask` 在 r150 是单个
   SpriteMask 的承载 Sprite 轮廓，动态 compute 场不能充当 mask 源；保持该限制并在文档写明，
   不用空实现假装支持。
