# PEV 翻译器契约（Translator Contract）

**版本：Contract 1（2027-01-01 定稿）**  
**状态：这是 PEV 开发者语言的唯一最高契约。** `v3.0.0` LTS 已于 **2027-01-02** 正式发布（`PEV.Core-3.0.0.zip`（Core + Host）、`PEV.Studio-3.0.0.zip`、7 个官方 `.event` 包、`SHA256SUMS.txt`；最终证据见 `docs/evidence/2027-01-02-v3.0.0-release/README.md`）。旧 GitHub Releases 已全部下架：`lts-2.1.0` 等仅保留无可执行 Release 的历史 git tag，`v3.0.0-rc.1` 的 Release/tag 已删除；`v3.0.0` 为唯一 Latest。`v3.0.0-rc.1` 仅作历史预发布，**整体不受支持**。

本契约取代 `docs/FINAL-LTS-VERDICT.md` 中的无条件 GO 结论及 `docs/LTS-SPEC.md` 中任何与本文件冲突的承诺；旧文件仅作实现快照与历史记录。它不描述每一项实现细节，也不穷举未来所有能力——**§2 是下限，不是上限。**

## 0. 一句话：PEV 是翻译器，不是“永远不变的游戏内核”

```text
开发者语言（Contract：稳定、只增不减）  ⇄  PEV 翻译器  ⇄  游戏方言（r152 内部，随更新变化；r150 为历史基线）
   manifest · 参数 · 生命周期 · Host API       Core + Host            LevelEvent、scnEditor、scrDecoration…
   pev.* · 存储语法 · 原生语义
```

- 走向开发者：把游戏的原生对象、生命周期、变换、深度、遮罩、编辑器行为翻译成统一接口和语义。
- 走向游戏：把开发者声明的事件、参数、资产和调用翻译成游戏实际能显示、能编辑、能保存、能撤销的行为。
- 游戏更新时，**只改变右边的“游戏方言→开发者语言”映射**。左边的词、名字、语义保持不变。
- 这份契约的目的就是让这条“翻译接口”有据可查：开发者写一次，游戏更新后仍能运行。

## 1. 规范用词与适用范围

- **必须 / MUST**：有代码或检查工具验证，不满足即阻断发布。
- **应当 / SHOULD**：默认要求；例外必须在已知问题/变更记录中说明。
- **可以 / MAY**：可选能力，不构成旧事件的前提。
- **禁止 / MUST NOT**：不能发布；已有名称和语义不能在未引入新 Contract 版本的情况下改变。

“Contract”只约束**开发者可见的语言**。内部类、文件位置、私有接口、具体实现算法（例如 Core 内部与 Host 之间的分工、渲染 pass 的实现、数据结构的实现）不是 Contract 本身，可以为了游戏更新而改。**但不得因此改变开发者语言的名字、签名、默认值或可观察语义。**

## 2. 冻结的开发者语言（v1 基线）

**以下是最低冻结面。** 发布时冻结的内容以 `tools/abi/` 中的机器快照和仓库中明确的规范文档为准；文档给语义，快照给名字。今天未列出的东西可以以后**追加**；已经公开的名字不能在实装后被删除、改名、改签名或悄悄改含义。

| 面 | v1 冻结内容（最低范围） |
|---|---|
| 事件包与 manifest | schema 2；`packageId`/`id`/`version`/`kind` 等已存在的字段名和语义；`kind: action \| decoration`；参数类型名及 JSON 形状；`File`/`fileKind`；`capabilities`；`history` 工具规则的已有承诺 |
| 生命周期 | `PEV.Contracts.Lifecycle` 的 `IPevEventModule`、`IEventRuntime`、事件回调的触发语义与单位；`IParamSnapshot`、`IParamMutation` 的读取/写入语义；`ICoreServices` 的已有成员 |
| 原生对象语义 | `EventKind.Decoration` 的全局原生互动语义：拖动、缩放、旋转、深度、复制、撤销/重做、导出；已发布的四类载体（AddDecoration / AddParticle / AddText / AddObject）及参数面板承诺；已发布的全局/局部遮罩语义。具体尚未做进代码的条目只能先作为待实现阻塞项，不能在文档里冒充已支持。 |
| PEV.Contracts ABI | 已发布 `2.0.0.0` 程序集版本与 v2 497 项 baseline（当前 v3 621 项）；旧 2.x 事件依赖的成员**必须**保留。 |
| Host 公开 API | `PEV.Host.ADOFAI` 中所有已发布 public 类型、成员、枚举及 `Native` 之外的可观察语义（`IAdofaiHost`、`AdofaiHost`、查看类、位枚举）。Host 公开 API baseline 已生成并锁定在 `tools/abi/PEV.Host.ADOFAI-3.0.0.txt`（当前 **683 项** Contract-1 稳定面，含头部 SHA-256 校验；另 **34 项** `[Assembly-CSharp]` 逃生口按 §2.1 排除，`PEV.Editor`/`PEV.Registry` 内部类不导出）；旧事件引用 Host 也必须由兼容回归保护。 |
| 脚本 `pev.*` | `PEV.Core` 内嵌的顶层命名空间、方法名、参数个数/类型与已发布的回调语义；`onCompile/onStart/onTrigger/onUpdate/onLateUpdate/onPause/onRewind/onEditorPreview` 等回调名字属于契约。 |
| 存储语法 | `EditorComment(@PEV2 …)` 动作载体；`pev3:<Base64Url>` 统一对象载体；`pev2:` + `pev/<id>` 的**只读**兼容； `pev3` token 只在写盘编码行末尾出现，UI/`IParamSnapshot.Tag` 只给用户标签；UID 与无损保留规则。 |
| `PEV.EventSDK` / 对象 Contracts 已公开部分 | 已发布的名字、类型和语义同样只增不改；可选的辅助行为不是永久承诺的替代品。 |
| Studio / MCP 公共工具名 | 已注册的公共 MCP 工具名、必填参数与语义。以后可以新增工具/可选参数；禁止删除或改名已有工具。 |

运行时只读导出握手：`scope.export-only` 是 `ExportScope.Capabilities` 仅向原生模块导出 `Initialize`/`CollectExportAssets` 暴露的追加能力，普通 `CoreServices` 不声明它，manifest 的 `capabilities.required/optional` 不得列出它（否则会因宿主不支持而被拒）。原生模块应使用 `core.HasCapability("scope.export-only")` 判断只读导出上下文；该上下文中 `IPackageContext`/`ICoreServices` 均非空（由 `ScopedServices` 包装）。这是 §2.2 第 2 条允许的“追加新能力”，详见 AI 规范 `IExportAssetProvider`。

### 2.1 不属于永久兼容承诺的东西

- **`Native` 及直接使用 `Assembly-CSharp`/Unity 原生类型的引用**：这是逃生口，绑定当前 ADOFAI/Unity 版本；游戏删除某个原生类型/字段时，Host 无法从旧事件 IL 里“补回”它。使用 `Native` 的事件必须接受随游戏版本维护，不能计入“旧二进制永远不用重写”的全称承诺。`Renderer`、`Transform` 等 Unity 公共类型本身也随 Unity 版本，不在此限。
- 内部 Core/Host 代码归属、私有的 Harmony 目标、反射字段、源码文件布局、性能细节、非规范的错误文案。
- 未在一个已发布版本中正式列出的试验性字段/工具；它们可以不经兼容流程修改。**不要发布“半成品裸接口”还叫已经冻结。**

### 2.2 只增不减的具体规则

1. **禁止删除、改名、改签名、收紧旧参数**已发布的 Contract 成员；已有字段的默认值、单位、枚举值含义不得悄悄改变。
2. **可以追加**：新事件 id/包、新参数类型、新可选字段、新枚举值、新能力、新 Host view、新 MCP 工具/可选参数；旧事件必须能忽略它们。
3. **禁止给事件作者需要实现的旧接口追加成员**（例如 `IEventRuntime`、`IPevEventModule`、`IExportAssetProvider` 等）；新回调/能力必须做成新接口或 capability，由旧事件自行选择使用。
4. Host 实现的接口可以追加实现细节；包的二进制仍必须能被新 Host 加载。若做不到，升级 major Contract 并保留旧 Contract 运行路径，不能拿“新版本”当借口让旧事件变砖。
5. 对旧语义的纠错：先承认是契约变更，只能通过**新的 opt-in 能力/新 Contract 版本**提供；旧名字保留原语义（或在原义已不可能时明确 fail-closed 并记录）。
6. 会改变已存行数据的含义或需要迁移的事件包内容变化，必须伴随**事件数据版本**上升；纯包装/实现修复（不含参数或存储语义变化）可以保持数据版本，但 manifest **必须**用 `legacyContentSha256V1` 列出被替换的官方内容指纹，使旧 chart 的 content-hash / package lock 仍可解析。不得无白名单地同版本换内容。
7. 数据迁移必须可恢复：迁移前保留可回滚副本（至少自动备份/恢复说明）；不得无提示清掉玩家旧字段。

### 2.3 参数、条件与校验的规范性澄清（Contract 1，2027-01-02 起适用）

以下是对既有 manifest schema 2 语义的 fail-closed 澄清和规范化，不新增或改名公开类型/参数类型：

1. **参数默认值**：`Float` 为 Single 范围内有限数；`Int` 为 JSON 整数且 Int32 范围；`Rating` 为 Single 范围有限数且宿主 `Convert.ToInt32` 可转入 Int32；`Bool` 为布尔；`String`/`LongString`/`Color`/`File` 为字符串（`Text` 仍是 `LongString` 旧别名）；`Vector2`/`FloatPair` 为两个 Single 范围有限数组成的数组，其中 `FloatPair` 默认值**必须**提供；`Tile` 为 `[Int32, "Start"|"ThisTile"|"End"]` 且方向大小写精确；`Note` 不限制值。
2. **数值边界**：`min`/`max` 仅允许用于 `Int`/`Rating`/`Tile`（精确 Int32）与 `Float`/`FloatPair`（有限 Single 范围），且标量数、`min <= max`；对 `Choice`、`Bool`、`String`、`Vector2`、枚举等其他类型出现边界会拒绝。`min`/`max` 不会替代默认值校验。
3. **Choice 资源预算**：`Choice` 必须有 1..64 个唯一合法选项键（`[A-Za-z_][A-Za-z0-9_]{0,63}`，不得为 `value__`）及与某键完全匹配的默认值；对象选项存在且非 null 的 `value` 必须为字符串（null/缺失/空值条目在 Core/pack 被忽略，Studio 报错）。每个不同的“选项键（**顺序敏感**）+本地化标签”组合对应一个进程级动态 CLR 枚举，缓存可复用，但进程累计最多 4096 个且 Mono 不回收已发射类型。图表发布前按当前剩余预算逐包预留；放不下的包在发布前被隔离并记录问题（其事件按缺包只读保留），不消耗配额、不影响同谱其他包或后续谱面；公开 `EventRegistry.RegisterAll` 在登记前做包级预检并把尚未发射的预留保留到后续调用/发布或会话清理。达到上限后，新 Choice 包可能被隔离到编辑器重启；直接逐参数 `ToPropertyDict` 仍按单次上限 fail-closed，不能保证为其他包保留槽位。
4. **显式枚举**：`Enum:<Name>` 按运行中已加载程序集解析（内建别名 `Ease`→`DG.Tweening.Ease`、`ParticleArcMode`→`UnityEngine.ParticleSystemShapeMultiModeValue` 优先；支持全名、部分程序集限定与 AQN）。默认值必须是精确成员名或已定义整数值；数字字符串、浮点、组合字符串拒绝；省略默认仅当该枚举定义了 0 值。不可解析的旧式 AQN 只有在带有效 `options`/`default` 时按数据型 fallback Choice 接受。未限定简单名依赖运行时程序集扫描顺序，不能解析到枚举或被非枚举类型遮蔽时拒绝；全名在多个程序集重名时静态工具要求程序集限定。
5. **可见性条件**：`showIf`/`hideIf` 为偶数长度标量数组；引用必须指向本事件已声明参数，装饰 manifest 另可引用**当前 `nativeType` 家族真实存在**的原生载体字段（AddDecoration 全白名单；AddText 不含 tile/hitbox/failHitbox*；AddParticle 不含 opacity/tile/hitbox/failHitbox*；AddObject 不含 color/opacity/tile/hitbox/failHitbox*）。已声明或家族原生目标为 `Int`/`Rating` 时比较文本须可解析为 Int32；`Float` 须为有限数；`Bool` 仅接受精确 `true`/`false`/`Enabled`（JSON 布尔值规范化为小写文本）；数值 JSON 标量按 InvariantCulture 规范化，不受编辑器系统小数分隔符影响；其他类型按文本比较。未声明原生字段中宿主执行数值转换的 `rotation`/`opacity`/`failHitboxRotation` 按 Float、`depth` 按 Int 校验。显式 `null` 条件字段视为省略；数组中 `null`/对象/数组元素拒绝。
6. **元数据字段**：`order` 为 Int32 整数或 null；`hidden` 为布尔或 null；`unit`/`group`/`fileKind`/`fileType` 为字符串或 null；`decoration.nativeType`/`defaultColor` 为字符串，`decoration.hideNative` 为字符串数组。类型不符的畸形元数据返回 manifest 错误，不再以未捕获转换异常拒绝或静默字符串化。
7. **工具链边界**：Studio `validate`/MCP 与 `tools/pack_event.py` 对上述规则提供静态检查。`Enum:<Name>` 的静态校验只使用用户本机合法安装通过 `tools/HostEnumCatalog`（随仓库与 `PEV.Studio-3.0.0.zip` 的 `PEV.Studio/tools/HostEnumCatalog/` 分发零游戏数据源码）生成、写到仓库外并以 `PEV_HOST_ENUMS_PATH`（Studio/MCP 进程环境）或 `--host-enums`（`pack_event.py`；`studio/build.mjs --host-enums` 仅本地自检）显式提供的本地宿主枚举目录（见 `docs/HOST-ENUM-CATALOG.md`）；仓库不提交、任何 Core/Studio ZIP、bundle 或事件包不分发该目录；未配置目录时仅含 `Enum:` 的校验 fail-closed，非 Enum 校验不受影响；公共 CI 只使用合成 fixture。历史已公开副本的再分发许可风险另见 `KNOWN-ISSUES.md`。配置目录后它也不是运行时反射的等价物，差异**既有偏严也有偏宽**：静态目录包含运行时未必加载的框架程序集、全名重名/未限定简单名保守要求限定、自定义/未来程序集不在目录；Studio 的 JS Number 无法区分 JSON `1.0` 与 `1`、对部分 Float 边界更宽，而 Color/File 格式/安全路径与 Choice 条件选项更严；pack_event 对部分数值表示/上界更严。Core 运行时解析仍是最终门禁，所有已知差异必须记入 `KNOWN-ISSUES.md`。

## 3. 兼容等级：我们不承诺“所有层永远稳定”，但承诺这些

| 等级 | 承诺 | 例子 |
|---|---|---|
| **Contract v1（永久）** | 已发布名字/签名/几何语义不删不改；只追加。旧版本契约基线永远可引用。 | `ICoreServices`、`pev3`、`IAdofaiHost`、`pev.*`、manifest 2 |
| **Host 3.x 公开面** | 属 Contract v1；后续 3.x 的 Host 公开 API 仅追加，旧事件二进制须可加载；Host `AssemblyVersion` 使用固定主身份（3.0.0.0），重大身份变化只留给新 Contract 版本。 | `VisualDecorationView`、`AdofaiHost.For`、功能枚举 |
| **Host 内部 / 游戏适配** | **不是**开发者契约；可以随 ADOFAI 更新重写 | 私有字段映射、Harmony 目标、GPU pass 顺序 |
| **原生逃生口 `Native`** | 无长期二进制保证；仅在具体游戏版本上可用 | `scrDecoration`、`scrFloor` 成员、Unity 内部 API |
| **文档细节** | 规范文档可补正、澄清、翻译；不改变已发布名字/语义 | 修正笔误、补例子、更新截图 |

***“游戏更新、旧事件不用重写”只承诺 Contract v1 内的语言。*** 所有旧事件若只使用 Contract v1 的 Contracts/Host API（不碰 `Native`），必须在新 Host 下继续加载、编辑、保存；这是 LTS 的验收线。

## 4. 版本与变更制度

- **产品版本（SemVer）**：`v3.0.0` LTS 已于 2027-01-02 正式发布；`3.0.1` 及后续 3.x 补丁版本从该正式发布起存在。`3.0.0-rc.1` 仅为 Release/tag 已删除的历史预发布，不受支持，不得作为升级或兼容目标。
- **Contract 版本**：本文件为 Contract 1。以后只能以“新 Contract 版本追加”方式扩展；Contract 1 的旧词永远可查、可用。发布时基线文件是只读历史：`tools/abi/`（现有 Contracts 497 项）+ Host 公开 API + `pev.*`/manifest schema 快照。
- **数据版本**：事件 manifest 的 `version`（当前官方事件为 `2.0.0`，存储格式为 `pev3`）属于数据/事件体系，不等于产品版本。会改变参数/存储语义的内容变化必须提升数据版本并保留旧版本可迁移路径；纯实现/打包修复可保持版本，条件是 `legacyContentSha256V1` 覆盖旧指纹且没有语义变化。
- **版本映射**：`Translator Contract 1` 是本文档的开发者契约编号；运行时 `ICoreServices.ContractVersion == 2` 是 **Contracts ABI v2** 的编号，不是 Contract 文本序号。`PEV.Contracts.dll` 的 AssemblyVersion 为 `2.0.0.0`（ABI v2）而 FileVersion 为 `3.0.0.0`（产品）；`PEV.Host.ADOFAI.dll` 为 `3.0.0.0`；`PEV.Core.dll` 的 Assembly/FileVersion 为 `3.0.0.0`。产品版本 3.0.0、manifest schema 2、官方事件数据版本 2.0.0、存储语法 `pev3` 分属不同轴，不能互相比较数字大小。
- **旧内容锁**：2.0 / 2.1 / 已撤回 3.0.0 的旧包与当前 2.0.0 重新打包内容不同，但其 package lock 里记录了旧 `contentSha256V1`。manifest 可声明 `legacyContentSha256V1`（字符串数组，只允许新增）使这些旧锁仍能选中当前 provider；这也不改变数据版本，前提是没有参数/存储语义变化。这些旧锁字段只用于旧锁选择，不代表 `v3.0.0-rc.1` 受支持；rc.1 七包指纹不属于当前兼容白名单，旧 rc.1 谱面含官方事件行须删除重加或显式迁移。
- **旧程序集锁**：仅带有 `AssemblySha256` 的 v2.0.0 旧锁可用可选的 `legacyAssemblySha256V1`（字符串数组，只允许新增）白名单自己的旧 runtime DLL 集合指纹；它只用于旧锁选择，不替代当前原生包的 TrustGate 审批，也不覆盖脚本/素材。
- **变更记录**：每次增加使用 `CHANGELOG.md` 的 Added/Changed/Fixed/Security/Deprecated 记录；契约增补另记在 `docs/CONTRACT-CHANGELOG.md`（后续创建）。不删除已有条目。
- **合并条件**：一个 Contract 变更若会改变以前公开的名字/语义，禁止以“文档更新”合并；必须作为新 Contract 版本并保留旧路径。
- **契约增补不需要穷举未来**：先实现、验证、追加那一项；未列入 §2 的能力可以以后加，但不能给已发布的词改名或拆掉。

## 5. LTS 维护意味着什么

- 每次 ADOFAI/Unity 更新：允许修改 Host 内部/Core 内的适配和私有映射；必须重新跑契约基线检查、旧事件包回归与隔离实机；
- 游戏方言出现新“词”：可以在 Host 追加新 view、新能力、新可选接口；旧接口保持运行；新能力必须可发现（capability/extension）且文档化；
- 游戏方言删掉旧“词”：翻译器必须提供等价语义或通过新能力明确降级/不可用；**不得**静默把旧名称删掉、把旧事件变成无法解释的错数据；
- 实际维护范围与支持环境以 [SUPPORTED.md](./SUPPORTED.md) 为准；不支持无法兑现的永久 SLA。安全报告渠道见 [SECURITY.md](../SECURITY.md)，用户可读更新见 [CHANGELOG.md](../CHANGELOG.md)。
- **LTS 是承诺，不是形容词**：v3.0.0 已按 §6 门禁于 2027-01-02 正式发布并称 LTS；后续任何版本若未通过 §6 门禁，仍只能叫“候选/预发布”，不能叫 LTS 或最新正式版。

## 6. 成立的最低验收门禁（v3.0.0 LTS 已按此发布，后续 3.x 继承）

1. **基线**：`PEV.Contracts` v2 497 项与当前 v3 621 项 ABI、Host 公开 API（当前 683 项 Contract-1 稳定面，带摘要；另 34 项 `[Assembly-CSharp]` 逃生口按 §2.1 排除）、JS `pev.*`（当前 21 signatures / 9 callbacks）、manifest schema 要机器检查；任何删除/改名/默认值变化立即失败。
2. **旧事件**：已发布 2.0/2.1 事件包与旧谱（v2 载体）在新 Core+Host 下加载/编辑/保存/导出/重开；2.x→3 迁移有备份、可回滚；缺包只读降级。**v3.0.0-rc.1 不在支持范围**；rc.1 旧谱含官方事件行须删除重加或显式迁移。
3. **当前事件**：全部 7 个官方 3.x 包用**最终 release ZIP** 在隔离实机加载、编辑、保存、导出、重开，有提交内的报告和截图；包括当前 NoiseField mask 路径和四类对象实际路径。
4. **安全**：Studio/MCP 不得执行包 JavaScript、不得提供脚本模拟工具或逃生口；信任/撤销、路径穿越、资源预算有回归；P0 全关。v3.0.0 LTS 已彻底移除 `simulate_script`：MCP 为 15 工具公共面并永不执行包 JS，没有 Node vm 脚本模拟工具，也没有 `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION` 逃生口；TrustGate 仅对 `runtime/**/*.dll` 做 SHA-256 TOFU，撤销在下一次加载/重启后彻底生效，运行中已加载程序集不可卸载；脚本聚合资源（256 MiB/至多 8 并发引擎、CPU 2000 ms/5000 ms 滚动窗口）与 ColorGrading/Video/NoiseField 官方模块资源上限已文档化并有回归。
5. **发布**：main、tag、Core/Studio ZIP、7 个事件包、原始模板、SHA256SUMS、文档来自同一提交；构建脚本在干净 Windows checkout 可重建且哈希稳定；每个分发包带 LICENSE/NOTICE；没有同名不同内容的版本。
6. **文档**：根 README/AI/MCP/花名册只引用一个 Contract 源；旧裁决/坏链接/旧 hash 标为历史；不把“测试通过”写成“整个生态完成证明”。
7. **已知问题**：发布时没有未声明的 P0；P1/P2 写在 `KNOWN-ISSUES.md`，用户能判断它是否适合自己。

## 7. 对 AI / MCP 的读取与使用约定

1. 先读本契约；再读 `docs/AI-EVENT-SPEC.md`（manifest/script/Host 的详细语法）及生成的 API baseline。
2. 只使用已发布或标为实验的接口。**未列出 ≠ 自由发挥**；找不到能力就报告“当前 Contract 没有”，不要发明名字或调用私有反射。
3. AI/MCP 的 `validate`/生成文档必须引用同一 Contract 版本与快照；不能生成“文档存在、API 不存在”的代码。
4. 新增能力允许以后补，但不得以 prompt 或文档措辞“临时改词”；必须走契约追加。

## 8. 撤回历史与 v3.0.0 LTS 发布结果

- 2027-01-01：旧的 `v3.0.0` GitHub Release 和 `v3.0.0`/`lts-3.0.0`/`events-v3.0.0`/`studio-v3.0.0` 四个 tag 已撤回；旧 Release 元数据/资产哈希保留在审计留档中。
- 2027-01-02：`v3.0.0` LTS 正式发布，交付 `PEV.Core-3.0.0.zip`（Core + Host）、`PEV.Studio-3.0.0.zip`、7 个官方 `.event` 包与 `SHA256SUMS.txt`；最终证据见 `docs/evidence/2027-01-02-v3.0.0-release/README.md`。
- 旧 GitHub Releases 已全部下架：`lts-2.1.0` 等旧版本仅保留为无可执行 Release 的历史 git tag；`v3.0.0-rc.1` 的 Release 与 tag 已删除，rc.1 整体不受支持（旧谱含官方事件行须删除重加或迁移）。`v3.0.0` 是唯一 Latest。
- 仍存的 P1/P2 限制、信任/资源/证据边界、工具差异与不承诺事项以 `docs/KNOWN-ISSUES.md`、`docs/SUPPORTED.md`、`SECURITY.md` 为准；它们不是契约永恒的一部分，也不影响 Contract 1 已发布名字/语义的只增不减承诺。

---

**定稿原则：今天能冻结的先冻结；未来可以追加；已经交到开发者手里的词，永不删除、永不改名、永不改成另一个意思。**
