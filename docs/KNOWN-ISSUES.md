# PEV Known Issues（v3.0.0 LTS，更新至 2027-01-02）

本页是 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md) 的辅助状态说明，不是新契约，也不增加任何接口。它记录 **v3.0.0 LTS** 当前的已知限制、维护边界、残余风险与证据边界。审计与证据入口：[独立第三方审计](./THIRD-PARTY-AUDIT-2027-01-01.md)、[v3.0.0 LTS 发布证据](./evidence/2027-01-02-v3.0.0-release/README.md)、[历史候选 ai 实机证据快照](./evidence/2027-01-02-current/README.md)。

## v3.0.0 LTS 状态与已交付基线

- **正式发布**：`v3.0.0` LTS 于 **2027-01-02** 发布。产物为 `PEV.Core-3.0.0.zip`（Core + Host）、`PEV.Studio-3.0.0.zip`、7 个官方 `.event` 包（`CameraWarp`/`ScreenShake`/`Pulse`/`BlackHole`/`ColorGrading`/`Video`/`NoiseField`，共 8 个事件）与 `SHA256SUMS.txt`。最终哈希、构建报告与实机证据由发布负责人写入 [v3.0.0 LTS 发布证据](./evidence/2027-01-02-v3.0.0-release/README.md)；本文件不记录具体 ZIP 哈希。
- **旧 Release 已全部下架**：`lts-2.1.0` 等旧版本仅保留为**没有可执行 Release 的历史 git tag**；`v3.0.0-rc.1` 的 Release 与 tag 已删除；`v3.0.0` 是唯一的 Latest。已下载、缓存或经第三方镜像留存的旧构建（`lts-2.1.0`、rc.1 等）不在支持范围内，且仍带旧版行为（含旧默认启用的脚本模拟路径），不要使用。
- **支持矩阵**：Windows x64；ADOFAI r152（`Assembly-CSharp` build `3e8c565`, 2026-12-20）；Unity 6000.3.25f1；UMM 0.33.0.0。维护承诺见 [SUPPORTED.md](./SUPPORTED.md)：以冻结规范为核心，下一次 ADOFAI/Unity 更新若需适配则维护 Host/Core 适配；无固定日历 SLA/EOL。
- **机器基线与本机门禁**：Contracts v2 **497** / v3 **621**；Host 公开 API **683** Contract-1 项（含头部 SHA-256；按 §2.1 排除 34 项 `[Assembly-CSharp]` 逃生口）；JS `pev.*` **21 signatures + 9 callbacks**；MCP **15 tools / 2 prompts / 6 resources**；官方事件 **7 包 / 8 事件**；manifest **187 frozen vectors**（未配置本地枚举目录时 5 个依赖枚举成员的样例跳过）；storage **76 golden vectors**；legacy 指纹台账 **37 条真实资产**（六个来源：release-2.0.0、release-2.1.0、v3.0.0-rc.1、已撤回 release-3.0.0-20261231 各 7 个包；已由新版取代的 v3.0.0 20270102 来源保留 2 个历史 NoiseField 包 `AD095857…` 与 `68F18BB1…`；当前 release-3.0.0 7 个包。旧来源标记 legacy-eligible，当前 3.0.0 条目标记非 legacy，rc.1 条目的存在不构成对 rc.1 的支持）。NoiseField 新包把两个已公开 v3.0.0 历史内容哈希 `3ED992FD…`、`9EC51B…` 与对应程序集哈希补入 `legacyContentSha256V1` / `legacyAssemblySha256V1`，旧 v3.0.0 锁仍能选中新 provider 并按正常迁移流程升级。本机测试：Core **131**、Python **23**、NoiseField mask **10**、Studio 无游戏 **75 pass / 2 skip**、Studio 带 `ADOFAI_GAME_DIR` **77 pass**。
- **CI 范围（必须诚实）**：GitHub Actions 在 `windows-latest`、无游戏安装下只运行 Studio 的 `npm ci` → `npm test` → `npm run check:mcp`，以及 `check_script_api.py`、`check_official_events.py`、`check_manifest_contract.py`、`check_storage_contract.py`、`test_official_events.py`、`test_manifest_storage.py`。它**不运行** Core 131、Python 23、mask 10、`build_release.py` 或实机测试。CI 绿灯只表示 Studio/静态/规范检查通过，不是发布或实机证明。
- **证据**：最终发布证据见新目录。`docs/evidence/2027-01-02-current/` 是**历史候选 ai** 的快照，保持原样不修改；其中“3.0.0 不发布、不称 LTS”等表述是当时状态，已被 2027-01-02 正式发布取代。历史候选证据中的 alpha dump、shader WARN、实机范围等边界说明仍然适用于其采集对象，不等同于新的发布证据。

## 一、安全与信任边界

- **Studio/MCP 不再提供脚本模拟**：v3.0.0 LTS 的 MCP 公共面为 15 个工具，**MCP 永不执行包 JavaScript**；没有 `simulate_script`，没有 Node `vm` 脚本模拟工具，也没有 `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION` 逃生口——该历史环境变量不再启用任何能力（测试会显式设置它并断言工具不存在）。仓库内仅供自动化测试使用的 `studio/server/simulate.ts` 不注册为 MCP 工具、不被 Studio 生产路径调用、不能经环境变量启用。`validate` 是零执行静态检查，`simulate_graph` 只做图节点数值预览；运行时脚本行为与 Jint 帧耗时必须由游戏内试放验证，不能由验证报告或数值预览证明。
- **TrustGate 范围很窄**：只对 `runtime/**/*.dll` 的字节集合做首次信任 SHA-256 TOFU；**不覆盖**脚本、素材、manifest 入口声明、作者、发布者或整个包。相同 DLL 集合摘要共享一次批准；没有发布者签名、SBOM 或 provenance/attestation。撤销会持久化移除信任记录，但**只在下一次加载/重启后彻底生效**；运行中已加载的程序集不能卸载，撤销不是即时 kill switch，不能中途停止活动模块。没有游戏版本预检，Harmony 冲突/回滚只有代码路径，无自动测试覆盖。
- **被信任的原生代码在进程内以用户权限运行**：资源上限只约束脚本沙盒与三个官方原生模块，不是对可信第三方原生代码的 OS 沙盒；原生逃生口 `Native` 及直接使用 `Assembly-CSharp`/Unity 类型绑定当前游戏/Unity 版本，不在永久兼容承诺内。
- **脚本沙盒不是 OS 沙盒**：Jint 沙盒无 CLR/Harmony/任意文件系统访问，禁用 `Atomics`/`SharedArrayBuffer`，并受语句/时间/内存/API 上限约束；但脚本作者仍应只写可信代码。详见 [SECURITY.md](../SECURITY.md)。
- **旧构建与旧副本风险**：旧 Release 已下架，但用户磁盘缓存、第三方镜像、旧压缩包中可能仍存在 `lts-2.1.0`/rc.1 等旧构建，它们带旧默认启用的 `simulate_script`（Node vm 可逃逸到宿主进程）并可能带旧调试/模拟路径；这些构建不受支持、不推荐、不修复，请改用 v3.0.0 LTS 正式资产并校验 `SHA256SUMS.txt`。
- **host-enums 许可历史披露**：`docs/host-enums.json` 已从当前仓库树删除，不再随任何 Core/Studio ZIP、bundle 或事件包分发。此前它曾提交在公开树并随 Studio ZIP 分发，这些历史副本可能仍存在于 git 历史、缓存、归档或第三方镜像；其依据 ADOFAI/Unity 条款再分发的许可**从未确认**，属于未闭合的历史合规风险，不是当前交付物。现行方式是用本机合法安装本地生成到仓库外并显式提供（见 [HOST-ENUM-CATALOG.md](./HOST-ENUM-CATALOG.md)）；公共 CI 只用合成 fixture。

## 二、资源上限（官方模块与脚本沙盒，v3.0.0 LTS）

- **脚本**：每引擎 32 MiB；进程聚合内存 **256 MiB**，最多 **8 个并发引擎**可被接纳（第 9 个在初始化时失败；原始引擎配额 32 被聚合内存预算实质限制为 8；编辑器试放进入时同步释放脚本预览沙盒以免与运行态双倍计数，且允许最多 1 个同步临时 `compileOnly` 编译余量槽位，按每账户实际 `ReservedBytes` 记账）；聚合 CPU **2000 ms / 5000 ms 滚动窗口**，超限时按公平份额隔离超用调用者、保留轻量同伴；每调用 200,000 语句与各阶段时间预算；Windows 为当前线程 CPU 时间，非 Windows 回退单调墙钟；`Atomics`/`SharedArrayBuffer` 已禁用；紧空循环通常先被语句上限隔离。计时测试对冷启动/高负载仍可能敏感，以本地复跑为准。
- **ColorGrading**：LUT 单文件读取上限 **16 MiB**（内置与外部 LUT 均限）；LUT 缓存 **8 条 / 12 MiB 估算**（超限 LRU 淘汰，单条超预算拒绝缓存）；每模块活跃层 **8**（超限拒绝或淘汰最旧层并告警）。
- **Video**：FFmpeg **全局并发 2**、排队 **16**、等待 **60 s**（`Dispose` 时经 `CancellationToken` 立即取消排队等待）；帧缓存 **64 条 / 256 MiB**；单面 RT **≤ 8,294,400 像素**（更大的源会被缩小）；全局 **8 RT / 128 MiB 估算**；每会话 **16 个视频表面**；`ffmpeg` 只从系统 PATH 的**可信本地绝对盘符路径**解析（Windows 拒绝相对、盘符相对及 UNC/设备路径），不从谱面、包缓存或相对路径查找。
- **NoiseField**：**全局 12 个深度层**与 **256 MiB 估算 RT 预算**（跨所有驱动/编辑器预览）；超限时先回收本帧无区域的空闲层，仍超限则拒绝新层或跳过渲染并限频告警。
- 上述 RT 字节是估算值，属于有界的最佳努力预算而非硬 OS 配额；被信任的第三方原生模块不受这些上限保护，需要自行约束资源。`studio/server/simulate.ts` 等测试代码不参与运行时资源预算。

## 三、三个官方包的 `hideNative` 显式规范边界

PEV 宿主**已不再对普通载体强制隐藏** `decorationImage`/`maskingTarget`；实测在原生条件满足时玩家字段可见（历史候选 ai 证据：`maskingTarget shown_when_Mask=True`、`decorationImage shown=True`）。但以下三个官方包因其**自定义渲染器未实现对应原生语义**，在 manifest 中显式使用 `hideNative`：

- `BlackHole.event`：隐藏 `blendMode`、`maskingType`、`maskingTarget`。
- `Video.event`：隐藏 `maskingType`、`maskingTarget`、`syncFloorDepth`。
- `NoiseField.event`：隐藏 `blendMode`。

这是 v3.0.0 LTS 的**显式规范边界**，不是遗漏，也不代表“所有原生字段已归还/玩家字段完全归还”。不要对这些被隐藏字段的 Inspector 可编辑性、原生语义或实际渲染效果作承诺；若未来要让它们生效，需要实现对应原生语义或由维护者明确记录例外。除这三个包外，其他普通载体不再被宿主强制隐藏；作者自己使用 `hideNative` 时仍须如实披露。

## 四、兼容、迁移与不承诺事项

- **只增不减的面**：Contract 1、Contracts ABI、`pev.*`、manifest/storage、官方事件公开面、MCP 公共工具面。**Core/Host 内部实现不冻结**，下一次 ADOFAI/Unity 更新需要时允许修改 Host/Core 适配与私有映射，但不得改变开发者语言的名字、签名、默认值或可观察语义。
- **LTS 支持范围**：仅承诺 Contract 1 内事件与 2.0/2.1 旧包/旧谱兼容。`v3.0.0-rc.1` 是历史预发布、整体不受支持；其 7 个包的指纹/清单不在支持范围，用 rc.1 保存过且含官方事件行的谱面须删除并重加受影响事件或显式迁移。旧 `legacyContentSha256V1`/`legacyAssemblySha256V1` 字段只用于旧锁选择，由包 manifest 自报、由 provenance 台账支撑，但不绑定来源/签名，安全上仍可被同 `packageId` 包抄用公开旧哈希自证；legacy 台账记录真实资产不等于运行时能验证资产来源。
- **旧锁/迁移证据边界**：最终封存产物通过了旧 2.0 包 compat 9 模式，并在隔离实机中通过 `legacy-v20` / `legacy-v21`（8/8 行、旧 `pev2:`/`@PEV2` 载体、旧包指纹旧锁、`.pev3-migration.bak` 字节等于输入、备份失败不写盘、SaveAs 保留旧源、重开）。这两套旧谱夹具是**由真实旧包指纹派生的旧格式夹具**，不是旧 Core 运行时实际保存的文件；V3-09/V3-10 旧锁单测也含合成指纹。真实 2.0.0/2.1.0 旧包还通过了结构性 `legacy-packages` 实机探针（8 事件注册/插入/保存/重开/导出 PASS），但其 r150 时代内嵌 native bundle 在 r152 会打印缺失 shader WARN，旧 native 二进制自身完整视觉渲染未验证；旧锁图表由当前 3.0.0 provider 包渲染。`compat/`、`noise/`、`legacy-packages/` 的原始日志、谱面、adozip 已随 [最终发布证据](./evidence/2027-01-02-v3.0.0-release/README.md) 入库；日志不含独立候选 DLL 哈希，候选绑定由证据目录中的构件哈希/构建日志/封存件提供。
- **不承诺**：任意未来游戏版本无需适配、非 Windows 平台、直接 `Native`/Unity API 长期二进制兼容、永久资源隔离、固定日历 SLA 或 EOL 日期、所有原生字段在 Inspector 中可见可编辑、或对 `v3.0.0-rc.1` 的任何支持。

## 五、仍存的已知限制、工具差异与残余债务

### 5.1 实机/编辑器证据范围与残余边界

- **最终 v3.0.0 已实机验证**（见 [发布证据](./evidence/2027-01-02-v3.0.0-release/README.md)）：封存 `Core-3.0.0.zip` + 7 官方包通过 `all-loaded` / `all-roundtrip`（8 个官方事件非默认参数逐值保存、重开、导出）、`native-e2e`、`trust-revoke`、`legacy-v20/v21`、6 个遮罩像素场景与 3 个触点可见性场景。`all-roundtrip` 报告 413 PASS / 0 FAIL；`native-e2e` 报告 502 PASS / 0 FAIL；NoiseProbe 19/19 `DONE`（由隔离运行器在 `DONE` 后终止进程）。
- **真实 Inspector 证据**：可见窗口 `native-e2e` 的 AddText / AddParticle / AddObject 三张真实 UGUI Inspector 截图非黑像素为 198334 / 198706 / 199489，三个家族均 `selected=True inspectorOpen=True panelActive=True controlsActive=4`；覆盖真实原生行创建、原生字段类型、非默认编辑、Undo/Redo、Remove+Undo、保存/重开/导出。**边界**：选择与打开面板由真实编辑器 API 触发，不是人工 OS 鼠标点击录像；三家族落行由合成 `test.native-families` 探针事件覆盖（非官方 7 包新增类型）；官方 7 包实机仍使用 `AddDecoration` 或 `@PEV2` action 载体。AddText/AddParticle/AddObject 家族本身已具备真实行/面板/编辑能力，但官方事件目录未把它们作为新增官方装饰事件发布。
- **NoiseField 像素证据**：同一帧关闭 HUD Canvas 后对比 OFF/ON 帧；`ApplyNativeMask` 在 `WarpActive`/`DilateRing` **之前**裁剪，因此海岸线、红边（`effect.y`）和 5-pass 外发光（`effect.z`）会沿遮罩边缘重新计算，不再被后置 `ApplyNativeMaskFinal` 硬切。`star-mask-inside`、`star-mask-inside-invert`、`text-mask-inside`、`text-mask-inside-invert` 与 `star-mask-outside`、`text-mask-outside` 同时验证：重算边缘/外发光带内存在可见变化（`edge_band_changed > 0`），而超出 `expandPx` 理论外扩半径的远端区域变化严格为 **0**（`far_changed == 0`）。**边界**：圆形遮罩来自 `mask_circle.png` SpriteMask，`star`/`text` 只是被遮罩的目标；r152 实机 `DisableV15Features=True` 走 legacy SpriteMask provider，未证明 live SpriteAlphaMask 路径。未覆盖官方外的 multi-tag 同层、双 cutoff、非对称 mask 的像素断言；`test_noisefield_mask_contract.py` 仍是源码正则 + 手写 CPU 模型，不执行 HLSL。`*-alpha.png` 是 RGB 灰度目标形状 dump（alpha 恒 255），不是遮罩合成图。
- **NoiseField 触点可见性**：`UpdateContacts` 的原始区域/反转奇偶判断只作为候选；`ApplyNativeMask → WarpActive → DilateRing → ExportMasks` 之后，才对候选星球位置回读本帧最终导出的 `MainOutRt` / `AuxOutRt` 主体通道（active `.r`、disabled `.a`、ready `.r/.g`）。被遮罩裁掉或被位移移走的原始几何不可见，既不增加 `contactCount`、不创建/刷新 `ContactSlot`，也不会把主着色器切到 hover；仅 outline/glow 单独外扩的区域不算噪域主体。无触点时保留第一次导出；有触点时 `BuildTouch` 只写 `_AuxCompose.a`，随后再导出一次 `AuxOut` 供 hover shader 使用。回读为同步 1×1 `ReadPixels`，仅对原始几何命中的星球触发；若回读失败则 fail-closed（不产生触点）并限频告警，可能牺牲触点而不是保留幽灵触点。`rect-contact-inside` / `rect-contact-outside` / `rect-contact-normal` 以真实圆形 SpriteMask + Rect 噪域验证：inside 仅中心可见、corner 隐藏；outside 仅 corner 可见、中心隐藏；无遮罩两点都可见，且隐藏单点两帧后 `contactCount=0 / hover=False / slots=0 / gpuTouches=0`。**边界**：实机仅覆盖 r152 legacy SpriteMask 路径；同步像素回读在大量重叠层/星球同时命中时的帧时间成本未做长期压力测试；未单独对 `Ready` / `Disabled` 或 SpriteAlphaMask 路径做触点实机断言（主体通路由契约测试固定）。
- **历史注意**：候选 y 第 1 次 `test_game` 曾在 `create` 报告 DONE 后出现 UnityPlayer 退出期崩溃（非零退出码，原始日志未入库），后续候选及最终封存件重跑通过，但**退出期崩溃根因仍未定位**，仍作为历史风险保留披露。

### 5.2 Core 边界债务（维护边界，不是零耦合）

- Core 仍直接引用游戏/Unity/Harmony/UMM：`tools/check_core_boundary.py` 当前口径（排除 `Diagnostics`）为 **33 文件 / 12 `using ADOFAI` / 7 `using UnityEngine` / 5 `using HarmonyLib` / 19 HarmonyPatch**（含 `Diagnostics/` 的全部 tracked Core C# 为 37/16/10/7）；`csproj` 仍引用游戏程序集，Host/Core 仍有 `InternalsVisibleTo` 与内部 API 反向依赖，“游戏更新只动 Host 适配层”不是当前事实；LTS 允许随游戏更新维护 Host/Core 适配。该工具口径不证明零游戏耦合。

### 5.3 静态工具与运行时差异（双向）

- Studio `validate`、`pack_event.py` 与 Core 在已披露用例上对齐参数/条件/Enum 规则，但仍非运行时反射等价物：静态目录（配置后）含全部 182 个 Managed DLL 元数据，是运行时实际加载程序集的超集（如 `System.EnterpriseServices` 等可能工具偏宽）；未限定简单名仅白名单、重复全名须程序集限定、自定义/未来程序集不在目录（工具偏严）；Studio 的 JS Number 无法区分 JSON `1.0` 与 `1`，对 `Int default:1.0`、`order:1.0` 与部分 Float 上界放行而 Core/pack 拒绝；Studio 对 Color/File 格式、安全路径与 Choice 条件选项更严，pack 对部分数值表示/上界略严；Core 仍接受旧式不可解析但带有效 options/default 的 AQN fallback 与部分非数组/非对象集合边缘；Core 对 `nativeType` 先 trim 再精确匹配，工具拒绝带首尾空白；`showIf:null`/`hidden:null` 三端均视为省略，Core/pack 忽略 Choice 对象 null/缺失/空 `value` 而 Studio 报错；`TryCoerce` 低层对非白名单宿主类型仍宽松；`Ease` 省略默认/空白别名仍存在原生下拉与本地化边角。
- **Choice 生命周期上限**：进程级 4096 个动态枚举（选项顺序敏感 + 标签）不可回收（Mono 已发射类型不卸载）；图表发布前逐包预检并隔离超限包，公开 `EventRegistry.RegisterAll` 登记前预检并跨调用保留待发射预留，但直接逐参数 `ParamSpec.ToPropertyDict` 仍不预留、不校验 `showIf/hideIf` 上下文；公开 API 的 `ChoiceTypeLimitException` 为 internal（外部按 `InvalidOperationException` 捕获）。达到上限后新 Choice 包可能被隔离到编辑器重启。
- **旧畸形 v2 占位符（P2）**：移除宿主强制隐藏后，旧畸形 v2 占位符可能重新显示原始载体字段；`settings` 集合畸形仍偏宽松（P2）。

### 5.4 原生构建/规范缺口

- Studio `buildNative` 在已安装/已构建 `PEV.Host.ADOFAI.dll` 时会引用 Contracts + Host + UnityEngine DLL，手动探针编译引用 `HostBootstrap` 的源码成功；但仍未用 Studio 直接编译依赖 `PEV.EventSDK` props/helpers 的官方 NoiseField 全量源码，AI 规范仍缺完整 Host API/HOWTO 教程。`buildNative` 以当前用户权限运行本地 `dotnet`，只应用于已审查可信源码。
- `scope.export-only` 的跳过分支主要由实机日志间接验证，缺专门自动测试；`NF06`/NF02 等仍使用合成 `PropertyInfo`（未调用真实游戏构造器）。

### 5.5 CI、发布治理与供应链

- GitHub Actions 只跑 Studio/静态/规范检查（见上），不跑 Core 131、Python 23、mask 10、ABI/Host 基线、`build_release.py` 或实机；Actions 使用可移动 tag（未 SHA-pin）；无 SBOM、签名、provenance/attestation、发布自动化或固定 SLA；`main` 分支保护状态未作为发布验证项。
- 正式资产完整性依赖发布方提供的 `SHA256SUMS.txt`、构建报告与最终证据；本仓库文档不内嵌具体 ZIP 哈希。`build_release.py` 的干净树、NO 主机枚举数据、templates/notices/skills 逐字节校验等是构建自洽检查，不替代发布审查。

### 5.6 诊断/测试夹具

- `-Diagnostics` 旧套件因 `PEV.Bridge`/`PEV.Output` 已迁走仍编译失败（CS0234 ×3），`V2Harness` 把 CoreVersion 写死 2.1.0；Core 测试对 cwd/8.3 短路径敏感；计时测试存在冷启动/高负载偶发超时风险；Windows 线程 CPU 预算与非 Windows/墙钟差异、Studio 内核计时口径仍需按环境理解。

### 5.7 文档/证据隐私债务

- 历史文档与部分证据（README、构建日志、实机日志/报告）含本机盘符/用户名/`Administrator`；证据归档内部路径仍可能使用 `…20270106ai` 等运行标签而非目录日期；compat 原始日志/谱面/adozip 与退出崩溃原始日志未全部入库；证据日志只记版本/路径不记候选 DLL SHA-256，绑定依赖发布证据时间线。历史 `LTS-VERIFICATION.md` 等文档的失效链接/过时标签按历史快照保留；最终 v3.0.0 发布证据的覆盖范围与隐私债务以该证据 README 为准。

## 六、历史记录

- 2026-12-31 的 `v3.0.0` 正式 Release 已于 2027-01-01 撤回，其资产元数据留档于独立审计；不得再指向它作为当前发行。
- `v3.0.0-rc.1` 为历史预发布，Release/tag 已删除、不受支持；`lts-2.1.0` 等旧 Release 已全部下架，仅保留历史 git tag，无可执行 Release。
- 旧候选 `ai` 及更早候选（`D8D25FE8`、`A8DD0FA0`、`w`–`ai` 等）与 `docs/evidence/2027-01-02-current/` 仅作历史审计/证据快照保留，不代表 v3.0.0 LTS 的当前状态、哈希或支持范围。
