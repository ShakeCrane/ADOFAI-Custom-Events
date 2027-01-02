# Contract Changelog

本文件只追加；每条记录说明开发者语言/Contract 的增补、澄清与撤回事件。不要删除历史条目。

## 2027-01-01 — Contract 1 定稿

- 发布 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md)：定义 PEV 翻译器模型、开发者语言 v1 冻结面、只增不减规则、兼容等级、版本策略和最低验收门禁。
- 撤回 2026-12-31 的 `v3.0.0` GitHub Release 和 `v3.0.0` / `lts-3.0.0` / `events-v3.0.0` / `studio-v3.0.0` 标签；`3.0.0` 留作下一次真正满足本契约的正式发布号。
- 保留 `v3.0.0-rc.1` 作为历史预发布。
- 撤回 [FINAL-LTS-VERDICT.md](./FINAL-LTS-VERDICT.md) 的“无条件 GO”；将 [THIRD-PARTY-AUDIT-2027-01-01.md](./THIRD-PARTY-AUDIT-2027-01-01.md) 收入仓库。旧 `LTS-SPEC.md` 降为实现快照，不再作为对外承诺的最高文本。
- 尚未做任何开发者语言增补；本次只是初始 Contract 1 基线和状态纠正。

## 2027-01-01 — 修复候选中的契约澄清／追加

- Manifest 追加可选字段 `legacyContentSha256V1`（64-hex 数组）：允许旧 2.0/2.1/撤回 3.0 的内容指纹锁继续选中当前官方包；未删改任何既有字段或语义。
- 澄清数据版本规则：改变参数/存储语义必须升 `version` 并提供迁移；纯实现/打包修复可以保持数据版本，但必须用 legacy 指纹声明旧锁兼容。
- 修复候选（未发布）：Studio 默认禁用不安全 `node:vm` 模拟、Windows LF 门禁、许可 notices、NoiseField 最终遮罩裁剪/per-mask cutoff/per-target-tag、四类原生参数面板泛化、v2→v3 首次保存迁移前 `.pev3-migration.bak` 备份。`3.0.0` 仍未发布。
- Host 公开 API 3.0.0 基线生成并接入发布门禁（717 entries）；Core/Host/全部事件显式确定性编译，强制全量重建两次后 Core ZIP 与 7 包逐字节一致。
- JS `pev.*` 3.0.0 冻结基线（21 signatures / 9 callbacks，`tools/abi/PEV.Script-3.0.0.json`）纳入 Studio parity 测试，只允许追加；无既有签名/回调被删改。
- `tools/check_script_api.py` 接入 `build_release.py`：发版构建现在同时检查 Contracts 497、Host 717、JS 21+9 基线。

## 2027-01-02 — 候选 u/v 引入、w 继承的契约澄清／追加（仍未发布）

- Manifest 规范补记两个可选旧锁字段：`legacyContentSha256V1`（旧内容指纹）与 `legacyAssemblySha256V1`（仅 v2.0.0 旧锁的 runtime DLL 集合指纹白名单）。二者只用于旧锁迁移选择，不放松新原生包的 TrustGate，也不覆盖脚本/素材；不改变事件数据版本。AI 规范 manifest 章节与两份 changelog 已同步。
- 运行时参数类型边界澄清：manifest 仅接受文档列出的 14 类与 `Enum:<Name>`（旧 `Text` 作为 `LongString` 别名兼容）；运行时在解析时拒绝 `MinMaxGradient` 等内部 `PropertyType` 名。`LongString` 在宿主 `PropertyInfo` 字典映射为 `"Text"`；`File` 的 `fileKind` 仍为可选，缺省 `fileType=Audio`。不删除/改名既有公开类型。
- 原生透传语义澄清：只有声明类型与所选家族真实 `PropertyInfo.type` 严格兼容时才复用裸字段；`String`/`LongString` 可写原生 `Color`（旧 hex 语义）；显式 `Enum:<Name>` 必须匹配宿主 `enumType`；`Choice` 不复用原生枚举；不兼容声明改写到带命名空间的专属键，不再驱动/覆盖原生字段。`AddParticle.color`（`MinMaxGradient`）不得接收字符串。
- 追加运行时只读导出能力 `scope.export-only`：仅 `ExportScope.Capabilities` 声明、经 `ScopedServices` 向原生模块 `Initialize`/`CollectExportAssets` 可见；普通运行时 `CoreServices` 不声明，manifest 的 `capabilities` 不得列出。用于第三方/官方模块在导出上下文跳过 bundle/GPU 初始化。
- 版本映射澄清：Translator Contract 1 是契约文本编号；`ICoreServices.ContractVersion == 2` 是 Contracts ABI v2；Contracts AssemblyVersion `2.0.0.0`/FileVersion `3.0.0.0`、Host `3.0.0.0`、Core Assembly/FileVersion 修正为 `3.0.0.0`；manifest schema 2、事件数据版本 2.0.0、存储 `pev3` 是独立轴。
- 当前候选门禁数字：Core 无头 **116/116**、Contracts v2 **497** / v3 **621**、Host **762**（含头部摘要）、JS **21+9**、Python **17**、mask **8**、Studio 带游戏 **71/71**（无游戏 69 pass/2 skip）。`tools/build_release.py` 现单入口产出 Core ZIP + Studio ZIP + 7 事件 + `SHA256SUMS.txt`，模板/Studio 内嵌/单根/notices 交叉校验；`--replace` 只允许项目 `dist/release-*` 并采用备份-交换-回滚。`scope.export-only` 三个官方模块修复使实机 all-roundtrip 三条 shader WARN 消失；旧证据日志保留于 Git 历史。
- 支持环境与公开状态更新：当前实测为 ADOFAI r152（`Assembly-CSharp` 3e8c565, 2026-12-20），历史 r150 基线不再作为候选实测版本；`GitHub Latest lts-2.1.0` 与 `v3.0.0-rc.1` 的旧资产风险仍公开存在，3.0.0 未满足 §6，不发布、不称 LTS。

## 2027-01-02 — 候选 x 的契约澄清／纠正（仍未发布）

- `Enum:<Name>` 运行时解析补齐：短名/全名/AQN 与“类型名, 程序集短名”均按宿主真实 `enumType` 匹配；整数默认值在 manifest 解析期规范化为成员名再交给 `PropertyInfo`（避免真实构造器对 `as string` 抛异常）；不存在枚举、非枚举 CLR 类型、未定义数字/非法成员名在解析期失败；旧式 `Enum:...` 缺失类型带 options 的动态回退仍保留。
- `scope.export-only` 的“不可声明”从文字规则落为实际校验：`EventLoader` 拒绝 `capabilities.required` 与 `optional` 中的该名称；Studio `validate` 与 `tools/pack_event.py` 同步拒绝；`pack_event` 同时按运行时白名单校验参数类型与四个原生 `nativeType`。不新增公开声明面。
- AI 规范纠正：动作载体前缀为 `@PEV2 `（不是 `pev2:`）；用户 tag 的尾部空格分隔 `pev3:` token 为保留载体语法；`IExportAssetProvider` 说明明确 `Initialize` 收到非空 `ExportScope`/`ScopedServices`、`CollectExportAssets(instances)` 只接收快照、用 `core.HasCapability("scope.export-only")` 判定导出只读上下文；`llms.txt` 改指发布包名并把 2.x 指南标历史。
- 构建工具收紧：工作树有改动（含未跟踪文件）默认拒绝构建，`--allow-dirty` 仅用于本地非发布候选且输出标记为非 release-ready；`--replace` 仅允许内容全部为已知 `release-<version>` 构件的项目目录，按路径/类型/大小/SHA-256 校验并发改动；`--sync-templates` 与生成文档失败回滚；空目录 ZIP 拒绝。候选 x 由 `4c7f81a` 干净树重建，Core `5993E18F…`、Studio `B878AE08…`，9 构件 + SHA256SUMS 与证据一致。
- 当前门禁数字更新：Core **116/116**、Studio 带游戏 **72/72** / 无游戏 **70 pass + 2 skip**、Python **17/17**（构建后）、mask **8/8**、Contracts **497/621**、Host **762**、JS **21+9**；其余未闭合阻断不变，`3.0.0` 仍未发布。

## 2027-01-02 — 候选 y 的纠正与补强（仍未发布）

- 显式 `Enum:` 的宿主规范化：解析器把可解析的显式枚举规范化为 `Enum:<AssemblyQualifiedName>`（`ParamSpec.HostEnumQualifiedName`）再交给真实 `PropertyInfo`，短名/别名/部分程序集限定不再停留在 Core 接受域；无法解析、非枚举、未定义成员/整型、浮点/数字字符串/组合字符串默认值在解析期拒绝；缺失默认仅在枚举值 0 已定义时规范化为其成员名；旧式 AQN + options 回退在解析期用 `ValidOptions` 校验。真实 `PropertyInfo` 构造器仍未被 headless 116 项测试直接调用，官方 r152 实机日志只证明既有 `Choice`/`Enum:Ease`/`File(fileKind=Video)` 发布可用。
- 工具一致性：`pack_event` 的 runtime-only 能力比较改为 bytes↔bytes（此前 required/optional 均被放行）；Studio `validate` 将未知参数类型从 warning 升级为 error 并接受旧 `Text` 别名；`build_release` 在 git 不可用/异常时 fail-closed，`--replace` 要求顶层恰好为本版本全部已知构件（仍只按名称/类型确认，不做旧内容哈希认证），脏树/生成文档覆盖边界与空根 ZIP 仍按 KNOWN-ISSUES 披露。
- 实机：候选 y（`3751a5d` 干净构建，Core `50592FF2…`、Studio `BD3FA94F…`）第 2 次 `test_game` 9 模式通过、NoiseProbe 5 场景通过；第 1 次 `test_game` 在 `create` 报告 DONE 后发生 UnityPlayer 退出期崩溃（非零退出码），该事实已记入当前证据 README，未隐瞒。Core 116、Studio 72、Python 17、mask 8 在 y 源码上通过；计时测试仍有偶发超时，72/72 不是稳定门禁。
- 新确认的需主创决策/残余：NoiseField 官方 manifest `hideNative:["blendMode"]`；旧锁 legacy 白名单由包自报可被同 `packageId` 包复制；LTS 支持窗口仍 provisional；四类原生实机 UI、NoiseField GPU/像素、真实旧 2.0/2.1 锁与 `.pev3-migration.bak`、公开旧 Latest/rc.1 资产、TrustGate 撤销、opt-in 宿主逃逸、全局资源预算、Host API/HOWTO/buildNative、CI/SBOM/签名/provenance 均未闭合，`3.0.0` 不发布、不称 LTS。

## 2027-01-02 — 候选 z 的宿主兼容/默认值安全与玩家字段归还（仍未发布）

- 显式 `Enum:` 宿主名策略纠正：内建 `Ease`/`ParticleArcMode` 别名优先于任何扩展程序集的同名全局枚举（防止别名劫持）；真实 `PropertyInfo` 本身可解析的原始写法（`Enum:Ease`、`Enum:ParticleArcMode`、全局命名空间 `DecPlacementType`、Assembly-CSharp 全名、AQN/带程序集限定）保留原文，不再一律改写为 AQN，从而保留原生 Ease 下拉项与 `enum.Ease.*` 本地化键；仅真实宿主无法解析的写法改写为规范化 `Enum:<AssemblyQualifiedName>`。`NF06` 覆盖保留 `Enum:Ease`/`Enum:DecPlacementType` 与把不可解析短名改写为 AQN。
- 所有非 Enum 参数默认值在 manifest 解析期校验形状/范围：Float/Rating 有限数、Int 整数且 Int32 范围、Bool 布尔、String/LongString/Color/File 字符串、Vector2/FloatPair 两个有限数、Tile `[int, Start|ThisTile|End]`；畸形默认不再把异常带到真实 `PropertyInfo` 构造并拖垮整批发布。
- 玩家字段归还：`ChartEventPalette.DecorationPropertyVisibility` 不再因 `IsReservedDecorationParam` 强制隐藏 v3 载体的 `maskingTarget`/`decorationImage`；仅 `manifest.hideNative` 与原生 `showIf/hideIf` 生效。候选 z 实机中 PEV 载体 `decorationImage shown=True`，`maskingTarget` 在满足原生 `maskingType=Mask` 条件时 `shown_when_Mask=True`（实际 VisibleInside/OutsideMask 下的 False 来自原生条件，不是 PEV 强制隐藏）。仍非真实 Inspector 点击/截图。
- 构建器：`_worktree_state` 只认源码树自己的 `.git` 并要求 `git rev-parse --show-toplevel` 等于仓库根（父仓库无法把无 `.git` 归档报告为干净），`git status` 显式 `--untracked-files=all`；无自有 `.git` 默认拒绝，仅 `--allow-dirty` 允许本地非发布候选且该模式禁止写入 `dist/`；构建前复核 Jint 4.17.0 / Acornima 1.7.0 解包 DLL 的固定 SHA-256（Jint `A29683EF…`、Acornima `1B8EB7E9…`）。
- 候选 z（`df2844a` 干净构建）Core `28BD2DEC…`、Studio `BD3FA94F…`；`test_game` 本次首跑 9 模式通过（历史候选 y 首跑 `create` 退出崩溃仍归因未明）、NoiseProbe 5 场景通过；Core 116/116、Studio 72/72、Python 17/17、mask 8/8 不变。其余 KNOWN-ISSUES 所列 P0/P1 未闭合，`3.0.0` 不发布、不称 LTS。

## 2027-01-02 — 候选 aa 的宿主边界/默认值/构建依赖纠正（仍未发布）

- `Rating` 默认值按真实宿主 `Convert.ToInt32` 校验可转换到 Int32（不再与 Float 混用有限单精度判定）；`min/max` 按宿主类型校验：Int/Rating/Tile 必须为精确 Int32，Float/FloatPair 必须为 Single 范围有限数，其他类型拒绝；`ToPropertyDict` 对 Int/Rating/Tile 写 int、对 Float/FloatPair 写 float，避免 `Int max=2147483647` 被转 float 后溢出，并拒绝 min>max。所有非 Enum 默认值（含 Rating）与边界均在解析期及 `ToPropertyDict` 公共入口重新校验；直接构造 `ParamSpec` 不再绕过规范化/校验。
- Enum 宿主名策略纠正：`HostResolvesRawEnum` 按未 trim 的原始声明判断，`Enum: Ease` 等带空白文本改写为 AQN；mscorlib/corelib 仅保留完整名（`Enum:System.DayOfWeek`），`Enum:DayOfWeek` 等短名改写 AQN；内建别名目标显式通过 `DOTween`/`UnityEngine.ParticleSystemModule` 加载且别名不再回退全局同名类型扫描。`NF06` 增加空白别名、核心库短名、Rating/边界/直接 ParamSpec 用例；Core 116/116。
- Studio 模拟器 `vm` 超时放宽：init/onStart/replay onStart 1000ms，其他生命周期 500ms（降低冷启动/CI 抖动；无限循环检测仍有效）。候选 aa 实机 `test_game` 9 模式首跑通过、NoiseProbe 5 场景通过，`maskingTarget shown_when_Mask=True`、`decorationImage shown=True` 保持；当前证据更新为 aa。
- `build_release.py` 每次构建前执行 `npm ci --no-audit --no-fund` 从 lockfile 还原被 `.gitignore` 忽略的 `studio/node_modules`，避免被篡改的依赖注入 Studio ZIP；Jint/Acornima 固定 DLL SHA-256 校验保持。候选 aa（`7dd47ef` 干净构建）Core `E9FC520B…`、Studio `1C6E8FBC…`。
- 新披露/仍阻断：官方 BlackHole `hideNative` 还含 `maskingType/maskingTarget`，Video 含 `maskingType/maskingTarget/syncFloorDepth`；旧畸形 v2 占位符在移除强制隐藏后可能重新显示原始载体字段（P2）；Studio `validate`/`pack_event` 对 Enum/Choice/默认值/边界仍不等价于 Core（假绿）；HEAD `5a1c6ec` 远端 CI 实测 failure（模拟 vm 超时）；`Rating`/`Int` 越界 manifest 真实构造器 DoS 已在 aa 修复但缺真实构造器自动回归；其他 KNOWN-ISSUES 阻断未闭合，`3.0.0` 不发布、不称 LTS。

## 2027-01-02 — 候选 ab 的打包输出/直接 API 纠正（仍未发布）

- 构建完整性：`build_release.py` 构建前清空被忽略的 `src/**/bin,obj`、事件 `runtime`、`studio/mod/bin,obj` 与 `studio/dist`，并在构建后复核实际打包出的 Jint/Acornima SHA-256（不仅校验源码包输入），封堵旧 `bin/obj` 篡改绕过；脏树/`--allow-dirty` 构建只打印非发布候选标记，干净树 `--out`/`--replace` 构建打印 READY（不代替发布审查）。候选 ab（`bc4b8c8` 干净构建）Core `FB8886F4…`、Studio `1C6E8FBC…`；`test_game` 首跑 9 模式通过、NoiseProbe 5 场景通过。
- 直接 ParamSpec/边界：`Text` 直接构造在 `EnsureHostReady` 归一为 `LongString`；`Choice` 执行边界校验（拒绝 min/max）；`min/max` 解析仅接受标量数，JArray/字符串/超大值返回明确 manifest 错误而非未捕获异常；`Vector2` 列表边界仍不支持（宿主合法形状被 fail-closed 为解析错误）。Core 116/116。
- 新确认残余：单个合法 manifest 可放 4097 个不同 Choice 参数（287,750 B < 2 MiB），耗尽进程级 4096 动态枚举配额并让整谱/后续谱面只读占位（P1）；`FloatPair` 缺失默认值通过 Core 但真实 `PropertyInfo.Validate` 访问 null 默认会 NRE（P2）；`showIf/hideIf` 只校验偶数长度，不校验引用存在/比较值类型（P2）；`Choice` 边界在 `EnsureHostReady` 的 fork 之后已修复；`TryCoerce` 低层对非白名单宿主类型仍宽松（P2）；Studio `validate`/`pack_event` 仍与 Core 在 Enum/Rating/边界/Tile/默认值上不等价（P1 假绿）；四语 README 仍称玩家字段完全归还，而 BlackHole/Video `hideNative` 隐藏 maskingType/maskingTarget；CI `7dd47ef`/`dbee02a` 已 success 但范围仍窄；公开旧 Latest/rc.1 默认-on 风险未处理；其他 KNOWN-ISSUES 阻断未闭合，`3.0.0` 不发布、不称 LTS。

## 2027-01-02 — 候选 ac 的校验一致性/资源隔离/发布白名单（仍未发布）

- 发布白名单：Core/Studio 只打包 `docs/third-party` 的 `Acornima-LICENSE.txt`、`Jint-LICENSE.txt`、`README.md` 三份已审 notice；生成 ZIP 后复核精确集合与字节，忽略文件不再可注入。`pack_event.collect_files` 曾改为包形态白名单（manifest、根文档/图片、`assets/`、`script/`、`runtime/`、`included/` 与 manifest 精确引用路径），排除 `.cs/.csproj/.pdb/.user`、日志/密钥/临时/隐藏文件；7 个官方事件包哈希与文件集合不变（该过严白名单已在 ad 条目撤销并恢复任意资源布局）。Studio ZIP 同时携带 `host-enums.json`；ZIP 共 127 个文件 entries（109 notices + 7 模板 + 11 其他文件）。
- Choice 资源隔离：`TryReservePackage` 在图表发布前按 `Types` 缓存与已预留集合统计新增动态枚举类型；单包超出进程剩余 4096 预算时只跳过该包（问题列表记录，其余包照常注册），不消耗配额；`ChoiceTypeLimitException` 兜底；缓存命中不消耗配额；Core 新增 4097 包拒绝、仅剩 2 槽时好包预留/坏包隔离、填充至 4096、超限 typed error、缓存复用回归；Core 117/117。Mono 已发射类型不可卸载，进程上限仍在。
- 参数/条件：`FloatPair` 默认值必填；`showIf/hideIf` 必须为标量数组、引用本事件已声明参数（装饰允许白名单原生透传字段），Int/Rating 比较文本须为 Int32、Float 须为有限数、Bool 仅 true/false/Enabled；JSON 布尔条件归一为小写；`order` Int32、`hidden` boolean、`unit/fileKind/group` 安全读取；`ToPropertyDict` 为直接 Choice/旧 fallback Enum 生成并写宿主 AQN。
- 工具链有限用例对齐（**不是完全等价**；以随后 ad/ae 条目与 KNOWN-ISSUES 差异台账为准）：Studio `validate` 与 `pack_event` 在已披露用例上对齐 Rating 默认按宿主 Convert.ToInt32 语义、bound 仅 Int/Rating/Tile 精确 Int32 与 Float/FloatPair Single、Choice/Bool/String 等拒绝 min/max、Tile 方向区分大小写、Choice 1..64 唯一键与默认匹配、Enum 类型/成员/缺省/数值成员校验、FloatPair 缺省拒绝、showIf/hideIf 引用与 Int/Float/Bool 转换校验、order/hidden。该历史条目当时描述的是错误的桌面反射枚举目录（176 扫描/3355 枚举），已在 ad 条目用原始元数据目录（182/110/3419/32953）替代。Studio `buildNative` 在已安装或已构建 `PEV.Host.ADOFAI.dll` 时将其复制到隔离 refs；手动编译引用 `HostBootstrap` 的 C# 源码成功，但未直接编译依赖 EventSDK 的官方 NoiseField 全量源码。
- 候选 ac（`701033e` 干净构建）Core `A5987220…`、Studio `127B6225…`；`test_game` 首跑 9 模式通过、NoiseProbe 5 场景通过；本机 Core 117/117、Studio 74/74（带游戏；无游戏 72 pass/2 skip）、Python 19/19、mask 8/8、Contracts 497/621、Host 762、JS 21+9、边界债务 33/12/7/5/19。远端 CI 对 `5374da7`、`1187317`、`701033e` 均 success（仅 Studio 无游戏 + JS API）。
- 残余：原约② Core 边界、真实 Inspector/四类原生落行与 NoiseField GPU 像素证据、官方 BlackHole/Video/NoiseField `hideNative` 字段、真实 2.0/2.1 旧锁迁移与 `.pev3-migration.bak`、rc.1 旧谱、旧公开 `lts-2.1.0`/`v3.0.0-rc.1`、TrustGate/opt-in simulate 逃逸/全局资源上限、SBOM/签名/provenance/支持窗口仍阻断；`TryCoerce` 低层、Ease 默认/空白别名、旧畸形 v2 占位符可见性、真实旧锁自报等 P2 仍在；`host-enums.json` 需游戏更新后再生；四语 README 仍称玩家字段完全归还，隐藏字段需实现或主创豁免；`3.0.0` 不发布、不称 LTS。

## 2027-01-02 — 候选 ad 的原始元数据枚举/畸形元数据/兼容收集修复（仍未发布）

- 枚举目录纠正：`docs/host-enums.json` 改由 `tools/HostEnumCatalog/Program.cs` 使用 `System.Reflection.Metadata` 直接读取 r152 Managed 182 个 DLL 的原始 CLR 元数据生成（110 个程序集含枚举、3419 个枚举、32953 个成员，附每个输入 DLL 的 SHA-256），不再加载桌面 .NET Framework 反射，修复 `System.Net.HttpStatusCode.Processing`/`BindingFlags.DoNotWrapExceptions` 缺失和 `OrdinalIndexState.Indexible` 假成员。Studio/pack 只允许稳定的未限定简单枚举名白名单（`DecPlacementType`/`LevelEventType`/`TileRelativeTo`/`DayOfWeek` 与内建别名），其余须全名或程序集限定，避免 `Enum:Type`、`Enum:PropertyType` 被错误简单名扫描放行；`docs/HOST-ENUM-CATALOG.md` 说明来源/再生/许可/最小化，`studio/build.mjs` 校验目录结构并内嵌 bundle，Studio ZIP 同时携带 `host-enums.json`。
- Core 元数据解析：`unit`/`group`/`fileKind`/`fileType` 非字符串、`decoration.hideNative` 非字符串数组、`decoration`/`runtime` 非对象、`kind`/`packageId`/`id`/`version`/事件字段/选项对象值等畸形 JSON 类型现在返回明确 manifest 错误，不再抛未捕获 `InvalidCastException` 或静默字符串化；条件数组中的 `null` 也拒绝（字段自身 `showIf:null` 仍视为省略）。装饰未声明的原生字段中 `rotation`/`opacity`/`failHitboxRotation` 按 Float、`depth` 按 Int 校验比较文本（宿主 `ValueMatch` 会先于 PEV Postfix 转换）；新增 Core/Studio/pack 回归。
- pack_event 收集兼容：候选 ac 的包形态白名单静默遗漏 `shaders/`、`locales/`、`data/`、无扩展 `LICENSE`、大小写差异等合法资源；ad 恢复任意资源目录/扩展名，仅排除开发产物（`.cs/.csproj/.pdb/.user`）、VCS/编辑器输出目录、隐藏/系统属性、点文件/目录、常见密钥/日志/临时/包缓存后缀（含 `.ulf/.adofai/.adozip/.event/.zip`、`.log.*`）和敏感文件名。仍属凭据卫生而非内容 DLP；官方 7 包哈希不变。Studio/pack 同步校验 `unit/group`、`hideNative` 等畸形元数据及原生数值条件；修复 pack_event 条件文本对整数值浮点 JSON（`1.0`/`1e3`）的规范化、`showIf:null` 与 `hidden:null` 口径。
- 规范/文档：`TRANSLATOR-CONTRACT` 增加 §2.3（参数默认/边界/Publish 前 Choice 4096 预算与逐包隔离/Enum 解析与 fallback/条件转换/元数据字段/工具链静态差异的规范效力）；四语 README 更正 `decorationImage`/`maskingTarget` 为“PEV 宿主不再强制隐藏，但官方 BlackHole/Video/NoiseField 仍通过 hideNative 隐藏部分字段”并补 UMM 0.33.0.0 与日/韩 TOFU 范围；AI-EVENT-SPEC/llms 重新生成，修正表格竖线、Host 引用不等于可一键编译官方 NoiseField、Choice 生命周期上限、任意资源布局收集与静态目录限制。证据 README 修正 `buildNative` 旧句、8 事件实际为 5 个 EditorComment action + 3 个 AddDecoration 装饰、退出码仅命令观察不入报告归档。
- 候选 ad（`d08f52e` 干净构建）Core `3D224991…`、Studio `A820638E…`；`test_game` 首跑 9 模式通过、NoiseProbe 5 场景通过；本机 Core 117/117、Studio 74/74（带游戏；无游戏 72 pass/2 skip）、Python 19/19、mask 8/8、Contracts 497/621、Host 762、JS 21+9、边界债务 33/12/7/5/19。远端 CI 对 `4f2a643` success（无游戏目录 Studio + JS API），`d08f52e` 的远端 CI 亦 success（仅无游戏目录 Studio + JS API）。
- 残余更新：Core 引用边界、真实 Inspector/四类原生落行与 NoiseField GPU 像素证据、官方 hideNative、真实旧锁迁移/.pev3-migration.bak、rc.1、旧公开 Latest/rc.1、TrustGate/opt-in simulate 逃逸/全局资源、SBOM/签名/provenance/支持窗口仍未闭合；`pack_event` 仍为后缀/名称/属性排除而非内容 DLP、Windows 大小写/资源兼容已恢复；Studio validate/pack 与 Core 仍非逐字节等价（简单名偏严、数值 `1.0`、Color/File 格式、Float 上界、旧 AQN fallback、Choice 条件选项等差异）；直接 `ToPropertyDict`/`RegisterAll`/`PublishToGame` 公开 API 不经过逐包预检；Mono 4096 上限仍在；装饰原生条件仅校验已知数值类型，尚未逐族证明字段存在；`host-enums` 为 r152 快照需随游戏更新再生并需确认元数据再分发条款；`3.0.0` 不发布、不称 LTS。

## 2027-01-02 — 候选 ae 的原生条件家族/culture/收集安全修复（仍未发布）

- 原生条件家族：Core `DecorationParams.IsNativeConditionReference(manifest, name)` 按 r152 `LevelEditorProperties` 四家族真实字段表校验（数据与 182 DLL 一致；AddText 13 字段、AddParticle 12、AddObject 11、AddDecoration 20）；Studio `validate` 与 `pack_event` 使用同一集合。AddParticle 的 `opacity`/`tile`、AddText 的 `hitbox`/`tile`、AddObject 的 `color`/`opacity`/`hitbox*` 等缺字段引用在解析期拒绝，防止宿主 `propertiesInfo[key]` 抛 `KeyNotFoundException`。Core 的 `decoration.nativeType` 改为精确大小写（与工具一致），不再用忽略大小写的 `Enum.TryParse`。
- 条件数值与 locale：Core 条件数组中的 JSON 数值改用 `Convert.ToString(raw, InvariantCulture)`，修复 `de-DE` 等小数逗号 locale 将 `0.5` 写成 `0,5` 后被 Invariant 解析误拒；新增 de-DE 回归（已声明 Float 与 native rotation 0.5）。`EventRegistry.RegisterAll` 在登记前运行 Choice 包级 `TryReservePackage`，公开登记入口超限时在写入 `ById`/发射类型前抛异常；逐参数 `ToPropertyDict` 仍按 4096 上限 fail-closed，`ChoiceTypeLimitException` 仍为 internal（外部按 `InvalidOperationException` 捕获）。
- 静态枚举重复全名：Studio/pack 对无程序集限定且多个程序集存在的完整名（如 `System.ExceptionResource`/`System.ExceptionArgument`）返回不可解析并要求程序集限定；`System.ExceptionResource, mscorlib` 与 `System.Net.HttpStatusCode.Processing` 等有效成员通过。明确静态目录包含全部 Managed DLL 是运行时已加载程序集的超集（如 `System.EnterpriseServices` 在工具可接受而 Core 未必解析）。
- pack_event 卫生/兼容：`_check_entry` 拒绝 `st_nlink>1` 的硬链接普通文件；排除目录名改用小写比较（`Bin`/`Obj`/`__PyCache__` 等）；敏感后缀扩展 `.ppk/.kdbx/.jks/.gpg/.ovpn` 与 `.env.*`/`id_*.*`，敏感名扩展 `id_ecdsa_sk`/`id_ed25519_sk`/`id_rsa.txt`/`private-key.txt`/`service-account.json`/`token.json`；`.log` 规则收窄为结尾或 `.log.<digits>`，保留 `shaders/dialog.log.json` 等合法名称；Choice 对象非字符串 `value` 现在报错而非忽略。仍为凭据卫生而非内容 DLP。
- 规范/文档：`TRANSLATOR-CONTRACT §2.3` 修正 Choice 键为 `{0,63}`（最多 64 字符）、缓存身份含选项顺序、原生条件家族字段、重复全名要求限定、数值 Invariant 规范化、工具双向差异；`HOST-ENUM-CATALOG.md` 记录 182/110/3419/32953、第三参数 label、重复全名与未加载程序集限制；四语 README 保持实际 hideNative/UMM/TOFU 披露；CHANGELOG 将过期 176/3355 改为 182/110/3419/32953；CONTRACT-CHANGELOG ac 历史条目修正 127 entries 归属并标注“有限用例对齐、非完全等价”；AI-EVENT-SPEC/llms 重新生成并补家族/顺序/重复名/硬链接说明。
- 候选 ae（`69dcbed` 干净构建）Core `879D7611…`、Studio `1A30058B…`；`test_game` 首跑 9 模式通过、NoiseProbe 5 场景通过；本机 Core 117/117、Studio 74/74（带游戏；无游戏 72 pass/2 skip）、Python 20/20、mask 8/8、Contracts 497/621、Host 762、JS 21+9、边界债务 33/12/7/5/19。CI `d08f52e`/`00308ba`/`69dcbed` 均 success。
- 残余：Core 引用边界、真实 Inspector/四类原生落行与 NoiseField GPU 像素、官方 hideNative、真实旧锁迁移/.pev3-migration.bak、rc.1、旧公开 Latest/rc.1、TrustGate/opt-in simulate 逃逸/全局资源预算（新增 ColorGrading LUT 无读入/缓存上限、Video RT/FFmpeg 无实例/并发上限、NoiseField 层/RT 无全局预算）、SBOM/签名/provenance/支持窗口仍未闭合；12 核满载 12 个 Core 测试并发曾 8/12 因 400ms 墙钟预算失败，门禁稳定性待修；直接 `ToPropertyDict` 仍无包级预留；Core 对非数组 `params/groups/settings` 等集合畸形仍偏宽松；Studio JS Number 对 `1.0`/`3.4028235e38` 偏宽、pack Float 上界略严、静态目录对未加载程序集偏宽/简单名与重名偏严；`Ease`/`TryCoerce`/旧占位符 P2 仍在；`host-enums` 元数据再分发许可未确认；`3.0.0` 不发布、不称 LTS。

## 2027-01-02 — 候选 af 的 owned 条件/跨调用预留/文档治理与 Agent skill（仍未发布）

- 条件运行时：`DecorationParams.CheckIfShownPatch` 对 owned 规则不再因宿主原值为 false 提前返回，统一用 PEV 严格 AND/类型化比较；`MatchesParam` 对 Bool 同时识别 `Enabled` 与 JSON 布尔，修复宿主 ValueMatch 不处理 Color/LongString/MinMaxGradient 时条件永不显示与 `Enabled` 判假。新增参数化 CheckIfShown 回归（Bool Enabled + Color showIf）。该覆盖仅对 PEV 注入/拥有的规则生效，不改变原生规则。
- Choice 公开 API：`EventRegistry.RegisterAll` 把尚未发射的 Choice 预留保存在 `PendingChoiceReservations` 并跨调用累计，`TryReservePackage` 计算 pending 时过滤已发射 identity；`ClearChart` 清空。直接逐参数 `ToPropertyDict` 仍不预留、不校验 `showIf` 上下文（P2 残余）；`ChoiceTypeLimitException` internal。
- pack_event/tools：硬链接检查移至排除名过滤之后（排除的 `*.log` 硬链接不再阻断整包）；轮转日志规则覆盖 `.log.<digits>[.gz]`/`.log.old|gz|bz2|xz|zip|txt`/`.log.YYYY-MM-DD` 且保留 `dialog.log.json`；补充 `client_secret`/`service_account`/`private_key`/`id_*` 前缀、`.p8/.keystore/.kdb` 等；仍非内容 DLP。`HostEnumCatalog` 接受可选第三参数覆盖 label（usage 更新）；`studio/build.mjs --tools-only` 复制 `host-enums.json` 到暂存根，带游戏/安装 Core 自检不再缺目录（无游戏 3/3 测试通过）。
- 文档治理/开放文档：四语 README 统一精装（banner/flow SVG、状态提示、快速开始、架构、文档地图、实际 hideNative/UMM/TOFU 披露），每份含只负责安装并调用 skill 的复制提示词；新增 `skills/pev-event-creator/SKILL.md`（grilling 访谈→复述确认→MCP/CLI 制作→校验交付）、`INSTALL.md`、`scripts/install.py` 与 5 份 references，随 Studio ZIP 分发（9 个 skill 文件；ZIP 共 136 entries）；build_release 逐字节校验 skill 集合。MCP instructions/get_capabilities 指向 skill/grilling，`design_event` 语言选项扩展为 zh-CN/en/ja/ko，新增 MCP 回归断言。`studio/README.md` 增加 skill 说明；新增 `docs/DOCUMENTATION-GOVERNANCE.md` 定义 MCP/README/四语/skill 同步矩阵与每轮 docs 审计 lane。AI-EVENT-SPEC/llms 重新生成（Choice 对象值措辞、收集/日志/凭据规则）。
- 规范台账纠正：CONTRACT §2.3 Choice 对象值精确为“存在且非 null 必须字符串；Core/pack 忽略 null/缺失/空值，Studio 报错”；KNOWN 移除“工具拒绝 showIf:null/hidden:null”的错误差异项，记录 Core trim `nativeType`、Choice 跨调用预留与直接 ToPropertyDict 不校验条件、`host-enums` 元数据再分发许可未确认的合规阻断；KNOWN/CHANGELOG 更新 182/110/3419/32953、Python 20、Studio ZIP 136 与候选 af。
- 候选 af（`cd40f30` 干净构建）Core `974FBBEB…`、Studio `1C14286F…`；`test_game` 首跑 9 模式通过、NoiseProbe 5 场景通过；本机 Core 117/117、Studio 74/74（带游戏；无游戏 72 pass/2 skip；`node build.mjs --tools-only` 3/3）、Python 20/20、mask 8/8、Contracts 497/621、Host 762、JS 21+9、边界 33/12/7/5/19。CI `69dcbed`/`e7f63a6`/`cd40f30` 均 success（仅无游戏 Studio+JS）。
- 残余：Core 引用边界、真实 Inspector/四类原生落行与 NoiseField GPU 像素、官方 hideNative、真实旧锁迁移/.pev3-migration.bak、rc.1、旧公开 Latest/rc.1、TrustGate/opt-in simulate 逃逸/全局资源（ColorGrading LUT 读入/缓存无上限等）、SBOM/签名/provenance/支持窗口仍未闭合；12 核 12 并发下 Core 墙钟计时门禁 6 轮 61/72 通过（8 次 400ms、3 次 25ms 合法脚本误杀），稳定门禁仍 P1；`--replace` 只认证名称+类型不认证旧内容；pack 仍是名称/后缀排除非内容 DLP；静态枚举目录包含未加载程序集/重复全名/简单名双向差异；Studio JS Number 偏宽；`ToPropertyDict` 直接 API 不校验条件/不预留；旧占位符 P2；`host-enums` 元数据许可未决；`3.0.0` 不发布、不称 LTS。

## 2027-01-02 — 候选 ag 的数值条件/文档许可/skill 参考与精确过滤（仍未发布）

- 条件数值：`DecorationParams.MatchesParam` 不再用 `raw.ToString()` 字符串比较 Int/Rating/Float；按目标声明类型（未声明原生字段 rotation/opacity/failHitboxRotation=Float、depth=Int）走 Int64/Int32 与 InvariantCulture 浮点容差比较，修复 de-DE 下 `0.5f` 变 `0,5` 以及尾零/指数/前导正号（`1.0`/`1e0`/`+5`）误判。owned `CheckIfShown` 覆盖保留宿主 `invisible` 与 `useGroups/groupName` 门控；Bool 识别限定 Bool 声明或原生布尔值，不再误伤字符串 `true`/`Enabled`。
- Core 集合畸形：`events`/`params`/`groups`/`options` 出现非数组、params/groups 条目非对象、options 条目非字符串/对象均返回明确 manifest 错误（`settings` 归一化仍为 P2）；`DecorationParams` 未引入 UnityEngine using，边界债务不变。
- pack/tooling：轮转日志正则精确到 `.log.<digits>[.gz]`、`.log.old|gz|bz2|xz|zip|txt`、`.log.YYYY-MM-DD[.gz]`（保留 `dialog.log.json`/`.log.1.json`）；凭据排除收窄到非图片的 `id_rsa/id_dsa/id_ecdsa/id_ed25519`（含 `_sk`）前缀、`private_key`/`client_secret`/`service_account`/`credentials`/`token_`/`.pem.*`/`.key.*` 等，并补充精确敏感名；先跳过排除名再检查硬链接，避免排除文件硬链接阻断整包。Studio/build_release 对 skills 使用显式 9 文件白名单（`pev-event-creator` 自身 8 文件 + skills/README.md），不再递归复制目录，避免未来被忽略的 `.env/.log/.key` 进入 ZIP。
- 文档/许可：四语 README 将项目许可从错误的 MIT 更正为 **AGPLv3**（与根 LICENSE 一致），统一 rc.1 整体不受支持/旧谱删除重加事件的口径，英文 README 修正 Build & test 锚点；`HOST-ENUM-CATALOG` 统一说明元数据已随公开 main/Studio ZIP 分发且再分发许可未确认；skill references 修正 hybrid 必需 native/script 双运行时、`open_project` 返回 `{name,revision,project,diagnostics,author,undo,redo}`（manifest/sources/graphs 在 project 下）、仓库/Studio ZIP 内规范与 pack 路径；MCP `get_capabilities` 增加 `locales:["en","zh-CN","ja","ko"]`，instructions 仅当用户明确要求时安装 skill。
- 候选 ag（`62f4a26` 干净构建）Core `54B7FE43…`、Studio `60DED50E…`；`test_game` 首跑 9 模式通过、NoiseProbe 5 场景通过；本机 Core 117/117、Studio 74/74（带游戏）、Python 20/20、mask 8/8、Contracts 497/621、Host 762、JS 21+9、边界 33/12/7/5/19。CI `f4f606b`/`62f4a26` success（仅无游戏 Studio+JS）。
- 残余：与 af 相同的大项（原约② Core 边界、真实 Inspector/四类原生落行与 NoiseField GPU 像素、官方 hideNative、真实旧锁迁移/.bak/SaveAs、rc.1、旧公开 Latest/rc.1、TrustGate/opt-in simulate 逃逸/全局资源预算含 ColorGrading LUT 无读入/缓存上限、SBOM/签名/provenance/支持窗口）；12 核 12 并发 Core 计时门禁仍可误杀合法脚本；`--replace` 名称+类型而非内容哈希；pack 名称/规则卫生非 DLP；静态枚举目录许可未确认/未加载程序集偏宽/重复全名与简单名偏严；直接 `ToPropertyDict` 不校验条件/不预留；`settings` 集合畸形与旧占位符 P2；`3.0.0` 不发布、不称 LTS。

## 2027-01-02 — 候选 ah 的脚本预算抗负载稳定性（仍未发布）

- `ScriptSandbox.BudgetedTimeoutConstraint` 在 Windows 改用 `GetCurrentThread`/`GetThreadTimes` 当前线程内核+用户 CPU 时间度量预算（每 8 次 Jint 约束回调查询一次；无限循环仍累积 CPU 时间被隔离；非 Windows/调用失败回退单调墙钟）。此前 12 核满载并发 12 个 Core 测试 6 轮仅 61/72 通过（8 次 400ms、3 次 25ms 合法脚本误杀）；候选 ah 相同 12 并发 3 轮 **36/36 通过**。
- AI-EVENT-SPEC/llms 更新沙箱预算说明：Windows 下时间预算为线程 CPU 时间，调度抢占不计入，非 Windows 仍墙钟；Studio Node vm 超时仍为墙钟。KNOWN 更新为已修复并保留非 Windows/Studio 口径说明。
- 候选 ah（`f4da48b` 干净构建）Core `A85C49AC…`、Studio `C71789E4…`；`test_game` 首跑 9 模式通过、NoiseProbe 5 场景通过；本机 Core 117/117、Studio 74/74（带游戏）、Python 20/20、mask 8/8、Contracts 497/621、Host 762、JS 21+9、边界 33/12/7/5/19；CI `f4da48b` success（仅无游戏 Studio+JS）。
- 残余：原约② Core 边界、真实 Inspector/四类原生落行与 NoiseField GPU 像素、官方 hideNative、真实旧锁迁移/.bak/SaveAs、rc.1、旧公开 Latest/rc.1 P0、TrustGate/opt-in simulate 逃逸/全局资源（ColorGrading LUT/Video/NoiseField 无全局预算）、`host-enums` 元数据许可、SBOM/签名/provenance/支持窗口仍未闭合；`--replace` 名称+类型非内容哈希；pack 名称/规则卫生非内容 DLP；静态枚举目录双向差异；直接 ToPropertyDict 不校验条件/不预留；`settings` 集合畸形与旧占位符 P2；Studio 计时/Node vm 仍墙钟；`3.0.0` 不发布、不称 LTS。

## 2027-01-02 — 候选 ai 的沙箱阻塞原语/返回复核与条件容差修复（仍未发布）

- `ScriptSandbox` 禁用 `Atomics`/`SharedArrayBuffer`（`Atomics.wait` 不再能无 CPU 阻塞宿主线程）；Windows 线程 CPU 预算移除每 8 次跳频，改为每次 Jint 约束回调读取；`_engine.Invoke` 返回后执行 `CheckFinal()` 复核完整预算，覆盖不触发循环约束的单条长语句；S11 新增两项回归（测试总数 117）；12 并发 3 轮 **36/36 通过**。
- `DecorationParams` Float 容差改为宿主 `Mathf.Approximately` 等价公式；skill `install.py` 安装时复制根 `LICENSE`（AGPLv3），`skills/README.md`/`INSTALL.md` 与 `studio/package.json` 同步；`pack_event.py` 补 `client-secret`/`api-token` 前缀；四语 README 限定 native-first 实机范围并统一英文锚点；skill 参考与 CHANGELOG/KNOWN 示例、CPU 空循环口径修正。
- 候选 ai（`c01ee4d` 干净构建）Core `58D8CDE8…`、Studio `8107C59E…`；`test_game` 首跑 9 模式通过、NoiseProbe 5 场景通过；本机 Core 117/117、Studio 74/74（带游戏）、Python 20/20、mask 8/8、Contracts 497/621、Host 762、JS 21+9、边界 33/12/7/5/19。残余与 ah 相同：原约② Core 边界、真实 UI/原生落行与 NoiseField GPU、官方 hideNative、旧锁/迁移/rc.1、公开旧 Latest/rc.1、`host-enums` 许可、TrustGate/资源上限/CI/供应链仍未闭合；`3.0.0` 不发布、不称 LTS。

## 2027-01-02 — v3.0.0 LTS 正式发布（最终）

- 正式发布 `v3.0.0` LTS（2027-01-02）：产物为 `PEV.Core-3.0.0.zip`（Core + Host）、`PEV.Studio-3.0.0.zip`、7 个官方 `.event` 包（8 个事件）与 `SHA256SUMS.txt`；最终哈希/构建/实机证据见 `docs/evidence/2027-01-02-v3.0.0-release/README.md`。旧 GitHub Releases 全部下架：`lts-2.1.0` 等仅保留无 Release 的历史 git tag，`v3.0.0-rc.1` 的 Release/tag 已删除，`v3.0.0` 为唯一 Latest。
- 状态与支持：Contract 1、ABI、`pev.*`、manifest/storage、官方事件公开面与 MCP 公共面只增不减；Core/Host 内部实现不冻结，下一次 ADOFAI/Unity 更新若需适配则维护 Host/Core 适配，无固定日历 SLA/EOL。支持矩阵为 Windows x64、ADOFAI r152（`Assembly-CSharp` `3e8c565`, 2026-12-20）、Unity 6000.3.25f1、UMM 0.33.0.0。`v3.0.0-rc.1` 为历史预发布、整体不受支持；LTS 仅承诺 Contract 1 内事件与 2.0/2.1 旧包/旧谱兼容，rc.1 旧谱含官方事件行须删除重加或迁移。
- 规范增补/澄清（不删改既有公开名字/语义）：明确 LTS 的兼容与维护边界；`Enum:` 静态校验改为用户本地生成目录（`tools/HostEnumCatalog`，输出到仓库外，经 `PEV_HOST_ENUMS_PATH`/`--host-enums` 显式提供），无目录时仅含 `Enum:` 的校验 fail-closed，非 Enum 不受影响，公共 CI 仅用合成 fixture，`docs/host-enums.json` 不再提交/随包分发（历史公开副本风险另行披露）；记录 Studio/MCP 移除 `simulate_script`（MCP 永不执行包 JS、无 Node vm 工具、无 `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION` 逃生口）；记录 TrustGate 仅对 `runtime/**/*.dll` 做 SHA-256 TOFU、撤销下次加载/重启生效、运行中已加载程序集不可卸载；记录三个官方包 `hideNative` 显式规范边界（BlackHole 隐藏 `blendMode/maskingType/maskingTarget`、Video 隐藏 `maskingType/maskingTarget/syncFloorDepth`、NoiseField 隐藏 `blendMode`，因自定义渲染器未实现对应原生语义；宿主不再强制隐藏普通载体 `decorationImage`/`maskingTarget`，不宣称所有原生字段已归还）。
- 资源上限（LTS）：脚本聚合内存 256MiB/至多 8 并发引擎（32MiB/引擎）、聚合 CPU 2000ms/5000ms 滚动窗口；ColorGrading LUT 单文件 16MiB、缓存 8 条/12MiB、每模块活跃层 8；Video FFmpeg 全局并发 2/队列 16/等待 60s、缓存 64 条/256MiB、RT 单面 ≤8,294,400 像素、全局 8 RT/128MiB、每会话 16 表面、仅系统 PATH 可信绝对路径 `ffmpeg`；NoiseField 全局 12 层/估算 256MiB RT。
- 机器基线与门禁：Contracts v2 497 / v3 621、Host 762、JS 21 signatures + 9 callbacks、MCP 15 tools / 2 prompts / 6 resources、官方事件 7 包/8 事件、manifest 187 frozen vectors（无本地枚举目录时 5 个 Enum 成员样例跳过）、storage 76 golden vectors、legacy 指纹台账 35 真实资产；本机 Core 128、Python 22、mask 8、Studio 无游戏 75 pass/2 skip、带游戏 77 pass。CI 只跑 Studio/静态/规范检查，不跑 Core/实机。
- 文档与证据：四语 README/banner、skill、Studio README、AI 规范/llms（由 `npm --prefix studio run docs` 重新生成）、HOST-ENUM-CATALOG/third-party、SUPPORTED/SECURITY/KNOWN-ISSUES/DOCUMENTATION-GOVERNANCE/CHANGELOG 同步为 v3.0.0 LTS 口径；`docs/evidence/2027-01-02-current/` 等历史候选快照保持不动。仍存的 P1/P2 限制、信任/资源/证据边界与不承诺事项以 `docs/KNOWN-ISSUES.md` 为准，不在本次发布中宣称全部关闭。

## 2027-01-02 — v3.0.0 LTS 第三方复核后基线收紧（追加澄清，覆盖发布）

- Host 公开 API 清理（不删改任何 `PEV.Host.ADOFAI.*` 开发者接口）：将 `PEV.Host.ADOFAI` 内误暴露为 `public` 的 6 个内部补丁/辅助类（`PEV.Editor.{DecorationPlacement,EditorIntegration,EditorReport,LocalizationPatch,PlaceholderReadOnlyPatch}`、`PEV.Registry.EnumLabels` 及嵌套类型）改为 `internal`（`PEV.Core.Tests` 通过既有 `InternalsVisibleTo` 访问）。`tools/check_host_abi.py` 强制禁止非 `PEV.Host.ADOFAI.*` 命名空间泄漏，并按 `TRANSLATOR-CONTRACT §2.1` 将 34 项 `[Assembly-CSharp]` 逃生口排除出 Contract-1 永久只增冻结面；锁定基线更新为 **683** 项 Contract-1 稳定面（含头部 SHA-256）。
- Studio 独立开箱可用：`PEV.Studio-3.0.0.zip` 随包附带零游戏数据的 `tools/HostEnumCatalog/` 源码（`HostEnumCatalog.csproj` 启用 `RollForward=Major` + `Program.cs`，ZIP 总计 137 项），仅下载 Studio ZIP 的用户无需克隆仓库即可用本机合法 ADOFAI 安装在仓库外生成本地目录；仍严禁随包或提交任何游戏派生枚举元数据。
- 脚本聚合内存预算双计修复：新增内部 `IHostRuntime.PreviewSuspendScripts()`，在 `RuntimeHost.StartPlayback` / 编辑态 `CompileChart` 与 `EditorPreviewHost.Update(playing)` 进入试放时同步释放编辑器脚本预览沙盒并按需重建；`ScriptProcessBudget.Account` 改为按实际 `ReservedBytes` 记账，并为同步 `compileOnly: true` 沙盒提供最多 1 个临时编译余量槽位。
- `VideoMediaConverter` 加固：Windows 下 `FindFfmpeg` 严格要求本地绝对盘符路径（拒绝相对、盘符相对及 UNC/设备路径）；`Dispose` 通过 `CancellationTokenSource` 立即取消排队等待。
- `PEV.LegacyFingerprints-3.0.0.json` 的 `release-3.0.0` 条目同步至最终封存件，`test_official_events.py` 全部 26/26 通过。更新后门禁：Core **131**、Python **23**、Host **683**（+34 逃生口）、Studio ZIP **137** 项。

## 2027-01-02 — NoiseField 触点以实际可见噪域为准（实现修正与旧锁兼容补齐，覆盖发布）

- 语义澄清（不新增/删除公开接口）：`pev.noise-field` 的星球触点/悬停状态只跟随实际可见的噪域主体。原始区域与反转奇偶仍作为 CPU 候选，但必须在 `ApplyNativeMask → WarpActive → DilateRing → ExportMasks` 之后，从本帧最终导出的 `MainOutRt`（active `.r` / disabled `.a`）与 `AuxOutRt`（ready `.r/.g`）在星球视口像素确认可见主体；仅 outline/glow 外扩不算主体，读回失败 fail-closed。被遮罩裁掉或被位移移走的原始几何不再创建/刷新 `ContactSlot`、增加 `contactCount`、切换 hover shader 或产生 GPU touch ripple；已有触点在离开可见主体时仍按既有的 0.1s 淡出动画消退。
- 渲染顺序：`BuildTouch` 移到第一次最终导出与 `UpdateContacts` 之后；它仍只写 `_AuxCompose.a`，有触点时再导出一次 `AuxOut` 供 hover shader 使用，无触点帧保留第一次导出。`ApplyNativeMask` 仍在 `WarpActive`/`DilateRing` 之前，后置 `ApplyNativeMaskFinal` 仍不调度，既有遮罩边缘重算像素语义不变。
- 旧锁兼容补齐（只增不减）：`pev.noise-field` 新包的 `legacyContentSha256V1` 追加已公开 v3.0.0 包内容指纹 `3ED992FD…`（`AD095857…`，自 `8c1e3b1`/`1b627fe` 起公开）与 `9EC51B…`（`68F18BB1…`，`b68a6bd` 遮罩边缘重建包），`legacyAssemblySha256V1` 追加对应 `0ED0E0F0…` 与 `9FF219DE…`。历史资产留档在 `dist/withdrawn/release-3.0.0-20270102/`，作为 `release-3.0.0-20270102` legacyEligible 来源纳入指纹台账；官方事件基线随 legacy 列表新增而更新，不删改任何既有公开面。
- 门禁更新：NoiseField 契约/模型测试 **10/10**；NoiseProbe 默认矩阵扩为 **19** 模式（新增 `rect-contact-inside` / `rect-contact-outside` / `rect-contact-normal`，真实渲染后向实际 `UpdateContacts` 注入合成星球并断言 `contactCount` / `hover` / `ContactSlot` / `GpuTouches`）；旧版 16 模式与 3 个新触点模式均通过后，最终封存件重新跑完整 19 模式。legacy 指纹台账 **37 条真实资产 / 6 个来源**，官方事件测试 **26/26**。
