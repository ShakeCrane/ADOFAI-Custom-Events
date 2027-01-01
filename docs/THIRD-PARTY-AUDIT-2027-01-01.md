# PEV 3.0 独立第三方批判审计（2027-01-01）

审计对象：`E:\Project\ADOFAI-Custom-Events`，`main` / `origin/main` = `19b53b3`，工作树干净。  
范围：全仓源码、全部 `docs/*.md`、README 四语、Studio/MCP、全部 `.event`、测试、发行产物与公开 Release；只读审计，未改仓库、未启动游戏、未碰真实 Mods 或 *Entrance to the Chaos*。  
方法：5 个独立只读审计线（Core/Host 边界、pev3 与原生对象、文档/Studio/MCP、红队/外部标准、门禁/发行复验）+ 主审交叉复核。

## 0. 第一页：结论

**如果你问“现在的成果是否已经是社区标准级 LTS、可否永久封板”：NO-GO。**

这不是说 3.0 没价值。3.0 是一个**工程质量明显高于普通 MOD 的 Release Candidate**：105 项无头回归、17 项 Python 工具链测试、497 项 Contracts v2 ABI 检查、全部原生模块与 Studio 构建 0 警告，这些本次都实际复跑通过；长期积累的 pev3、信任隔离、路径穿越防护、无头数据往返测试都是真的。  
但它离你定义的“社区标准级 LTS”还有 **真实的 P0**：发布物与 `main` 不一致；安全沙箱可逃逸；对架构和兼容性的公开承诺与源码事实相反。**我撤回上一轮“无条件 GO”的判断。**

最重要的七个问题（按综合风险）：

1. **P0 安全**：Studio MCP 的 `simulate_script` 用 `node:vm` 执行不可信 `.event` JS，并把宿主函数/对象传入同一 realm，可逃逸到 Node 进程（最小例：`pev.log.constructor("return process")()`）；工具还标了 `readOnlyHint: true`。只能用于你完全信任的脚本，或改为独立受限进程。
2. **P0 发布完整性**：`v3.0.0` 及其 3 个配套 tag 指向 `1a38a20`，`main` 是 `19b53b3`（多 1 个 NoiseField 修复、5 个文件）；Release/`dist/release-3.0.0` 的 `NoiseField.event` 是旧包 `F1BCFA…`，模板是 `CA18619C…`；同一产品版本仍写 `3.0.0`。官方“3.0.0 已 LTS”实际不含最新代码。
3. **P0 旧 3.0 谱兼容**：新 NoiseField 改动后 manifest 仍 `version: 2.0.0`，但 `contentSha256V1` 从 `0CAC8CE3…` 变为 `C96958D0…`；保存过的 3.0.0 谱带旧 content-hash 锁，打开当前新包时无候选且“允许迁移”的旁路又要求 `entry.ContentHash == null`，会让整个 NoiseField 变成缺包占位。不能在同一 version 下换内容。
4. **P0 对“干净内核”的叙事**：Core 仍然 26/52 个非诊断 `.cs` 文件直接 `using ADOFAI`；含大量 `scnEditor`/`LevelData` 直接调用、Harmony patch（团队计数 37–50 个，取决于是否计字符串/属性写法；Host 另有 20+）；`CoreServices.Editor` 仍返回 Core 自己的 `EditorHostImpl`，不转发给 Host。所谓“所有游戏适配/补丁在 Host”“游戏更新只改 Host”与源码相反。这最多是“十个服务实现迁走”，不是“内核与游戏解耦”。
5. **P0 契约只增不改未成立**：ABI 门禁只覆盖 `PEV.Contracts` 的 2.0 基线（497 entries），不覆盖 3.0 新接口、`PEV.Host.ADOFAI` 公开 API 或 JS `pev.*`；官方 NoiseField 已编译依赖 `PEV.Host.ADOFAI`（`AdofaiHost.For`、`VisualDecorationView` 等）。Host 的 `AssemblyVersion=3.0.0.0` 且 `NativeModuleLoader` 要求精确版本；未来单纯升 Host 版本就可能让旧 NoiseField 解析失败。`Native`（`scrDecoration`/`scrFloor` 等真实游戏类型）写进旧事件 IL；游戏删除字段时 Host 无法单方面兜底。
6. **P1 原生四类只做了一半**：`manifest.decoration.nativeType` 虽被解析，`DecorationParams` 只向 `AddDecoration` 的 `LevelEventInfo` 注入控件，`ChartEventPalette` 也只处理 AddDecoration 面板；没有任何官方包启用 `AddParticle/AddText/AddObject`。四类对象的“可用”目前仅是存储编解码 + 合成 `LevelEvent` 单测，不是可编辑的原生体验。
7. **P1 新 NoiseField mask 并非真硬裁剪**：`ApplyNativeMask` 只在 Warp 前清 `_Compose` 外部；`WarpActive` 仍可从内部采样回外部，`DilateRing` 继续外扩 glow，`BuildTouch` 还在 mask 之后写 `_AuxCompose`；最终 stencil 被设为 0。按 `VisibleInsideMask` 的原生语义应最终再裁一次。代码/文档仍宣称旧 Stencil 是最终实现，当前 `19b53b3` 没有任何对应实机证据/截图更新（证据仍是 `1a38a20` 的旧 9 场景）。

## 1. 你的五条愿望逐条裁决

| 你的目标 | 裁决 | 关键事实 |
|---|---|---|
| 1. 无缝内嵌、上限不封顶 | **部分达到，且“无上限”不可证伪** | Host 把很多 Unity/游戏对象公开出来，且允许 `Native` 直调；但核心仍强绑 r150；当前 release 落后；四类对象编辑器路径不完整；3D 已暂停。 |
| 2. 内核绝对干净 / 不半吊子 / 契约永不改 | **未达到所宣称的程度** | Core 50 左右游戏补丁、26 个文件 `using ADOFAI`；Contracts 仍暴露 UnityEngine 句柄；3.0 还往 Contracts 加游戏判定规则（ControlKeys/JudgmentInterceptor）；Host ABI/JS API 不在门禁内；扩展发现（`TryGetExtension`）没真正接线。 |
| 3. 像什么就真的是什么 | **存储层优先，原生体验未完成** | 官方 7 包全部只有 AddDecoration 类装饰；四类 carrier 只做存储；NoiseField mask 有反例（外扩）/多实例 tag 合并/min alphaCutoff 三处问题；新增 `ApplyNativeMask` 无当前实机证据。 |
| 4. 干净无感、不泄漏技术垃圾 | **普通单 token 主路径好，但证据不完整、边角仍有反例** | 单 token 正常剥离、pev3 保存、old v2 迁移主路径可工作；但无双 token 防抖（`tag="note pev3:A pev3:B"` 只剥一层，实时 UI 暂留 token）、真实图片 `pev/<id>` 被误清、缺包 v3 占位复制 UID 写不回、真实 UI/标签/复制/导出并没有当前提交的实机证据。 |
| 5. 完全解耦、随谱分发、人机轻松创作 | **未达到** | `AI-EVENT-SPEC`、Studio buildNative 完全不支持 `PEV.Host.ADOFAI` 引用；官方 NoiseField 靠仓库 csproj 才可构建；AI 规范/Studio 仍宣称完整单一真值。四语 README 链接的“3.0 验收”实际是 2.1 旧报告。 |

## 2. 额外应加入的“社区标准 LTS”审计维度（外部参照）

不是套认证；应把以下视为**可失败的支持契约**：

- **ISO/IEC 25010**：功能适配、性能、兼容性、可靠性、安全性、可维护性、可移植性。
- **NIST SP 800-218 SSDF**：威胁建模、代码审查、测试、漏洞响应、供应链保护。
- **SLSA Build Track L1 起**：脚本化、可追溯、可复现、来源证明；本项目现在无托管 CI、无 attestation、无 SBOM，ZIP 时间戳导致重建哈希变化。
- **OpenSSF OSPS Baseline / Scorecard**：固定依赖、CI 测试、安全策略、维护者与报告渠道。
- **SemVer 2.0.0 / Keep a Changelog**：公共 API 定义、已发布内容不可变、破坏性改动升 major、用户可读变更记录与弃用路径。
- **REUSE/SPDX**：每个分发包内附 LICENSE/NOTICE；第三方组件映射。
- **RFC 2119**：用 MUST/SHOULD 时必须有可测验收方法；“永久/无条件/100%”不可证伪，应改成范围+期限+退出条件。

还需要的维度：**发布物可重建性（commit↔ZIP↔SHA 可互证）**、**旧版本降级/迁移回滚**、**供应链与信任模型**、**Harmony 共存/游戏升级预检**、**全局资源预算与压力**、**安全披露渠道**、**bus factor/发布托管人**、**用户可读的支持期/EOL/SLO**、**第三方许可合规**、**文档与实现单一真相**、**本机路径/隐私清理**。

## 3. 其他 P1/P2（简要）

- **P1 Studio 门禁**：当前 `main` 干净检出实测 `npm test` 为 68/69，唯一失败为 `AI-EVENT-SPEC.md` 换行符（Windows `core.autocrlf=true`，索引 LF/工作区 CRLF，生成器 LF）；仓库无 `.gitattributes`。先前引用的 69/69 只在先运行生成器后的工作区成立。
- **P1 构建不可重现**：同一 HEAD 重新构建的 4 个原生事件 DLL、Core/Host/Contracts 与模板/Release 字节不同；NoiseField 重打包含哈希为 `15AEF6…`，既非模板 `CA18…` 也非 Release `F1BC…`；Core ZIP 重复构建 hash 不一致（条目时间戳）。可工作≠可复验发布。
- **P1 信任模型**：TrustGate 只按“runtime DLL 集合”哈希、全局白名单，不绑定包内容/作者/脚本/素材；批准后交换 JS、素材、入口声明不重审。撤销只提示重启。README 的“只授权可信来源”过强。
- **P1 v2→v3 自动迁移不可逆**：保存时自动清空旧 maskingTarget/decorationImage，但无迁移前备份/回滚；旧 2.1 核心不认识 pev3，降级即丢绑定。`File.Replace(..., null)` 只防写坏，不防无法回滚。
- **P1 文档系统性漂移**：`docs/EVENT-DEVELOPMENT-GUIDE` 仍把 maskingTarget/decorationImage 写作“内核隐藏的载体字段”；`docs/LTS-VERIFICATION` 是 2.1 旧报告且指向已迁走的 `PEV.Core/Bridge/*`；README/FINAL 仍写旧 bundle hash A304…、旧“Stencil 最终实现”；V2.2-OVERNIGHT/STUDIO-2.1.0-DECISION 等旧 NO-GO 无历史横幅；9 个历史短 SHA 已不存在（历史重写 + gc）；坏相对链接多处；“v3.0.0 标签全部原样保留”已不成立。README 指定的 `python tools/test_v2_suite.py` 是**静默空跑**（无 `unittest.main`），17/17 要靠 `-m unittest`。
- **P1 法律/合规**：Core ZIP 不含 LICENSE/NOTICE 和 Jint/Acornima BSD notices；7 个官方事件仅 NoiseField 有许可，Studio ZIP 无第三方 JS notices；历史 0.7.2/1.0 ZIP 曾带。仓库 AGPLv3 本身不是问题，分发必须带文本。
- **P1 支持契约缺失**：全库无 SLO/SLA/EOL/支持期/响应时间；没有 CHANGELOG、SECURITY、CONTRIBUTING、CODEOWNERS、`.github`；单作者 bus factor=1。
- **P2 版本身份**：`PEV.Core.dll` 实际 Version/FileVersion `0.0.0.0`（GenerateAssemblyInfo=false 未补），而 CoreVersion 返回 3.0.0；产品版本/ABI/manifest 数据版本没有用户可读映射；`studio/package-lock.json` 根版本仍 0.1.0；`STUDIO-SHOWCASE` 仍 2.1。
- **P2 测试真实性**：105 个无头测试并未装 Harmony；V3 的 encode 测试直接调 EncodePatch 是绕过 `TagEncodePatch`/真实 Hook 顺序；无真实 UI 控件/decorationTag/list/gameobject/tags/filter、无真实旧 pev2 装饰谱实机迁移、无当前 `19b53b3` GPU 路径截图的提交内证据；`test_game51` 主体是 2.0 旧包，diagnostics 会换 DLL。旧证据目录报告带 `20261231-0819` 临时路径，早于 HEAD 修复。
- **P2 合规/隐私小项**：`.claude/settings.local.json` 被跟踪且含本机绝对路径；证据/文档含用户名、主机名、CPU/GPU、`C:\Users\Shake...`；应清理/取消跟踪。
- **P2 性能/安全边界**：32 个脚本×32 MiB 堆理论上限 ~1 GiB，缺全局图预算/联合压力；73 个左右私有 Harmony target，无 r150 之外的启动预检/共存矩阵。
- **P2 合法输入反例**：有效 v3 行的真实 `decorationImage` 若恰等于 `pev/<eventId>`，WriteCarrier 仍无条件按旧标记清空；缺包 v3 占位复制后的新 UID 永远写不回（保留旧 token）；两个 SpriteMask cutoff 取全局 min 会用低阈值放宽另一个；alpha-mask 按层合并 tag，A/B 实例会互相被对方目标 mask 裁切。

## 4. 我建议的“真正可承诺”的重新分层

不要用“所有层永远兼容”。把承诺分层、可测、可退出：

1. **冻结层**：`PEV.Contracts` v2 旧 ABI（永久只读）；`pev2` 只读解析 + `pev3` 标签存储格式；manifest schema 2；旧事件数据不重写。
2. **稳定可演进层**：Host 3.x 的公开 API 生成 ABI 基线，`AssemblyVersion` 冻结为 major 身份，只升 FileVersion；只增不改；官方原生事件必须从 Host 公开 API 编译。
3. **逃生层**：`Native` 与直接 `Assembly-CSharp` 引用明确标注“跟 r150/game build 绑定，不承诺永久二进制兼容”，不计入 LTS 全称承诺。
4. **数据版本**：事件 manifest `version` 与包发行版本分开说明；内容哈希变化必须 bump 数据版本并保留旧包或提供显式迁移；禁止同 version 换字节。
5. **JS/`pev.*`**：单独 schema 基线 + 兼容测试，不靠“MCP 描述里写了”当合同。
6. **发布**：CHANGELOG + 支持矩阵 + 支持期/响应目标/出口条件；CI（Windows）从干净 checkout 验证、固定工具链、记录 GameDir 程序集 hash、产出 SBOM/签名 provenance；`main`/tag/Release/dist 同一 commit 同一哈希。
7. **安全**：`simulate_script` 不可信脚本必须离开宿主 Node；`trust` 至少绑定完整包摘要+作者/发布者，或坦率声明 TOFU；迁移前备份/回滚；许可证 notices 进每个包。
8. **文档**：所有旧决议标历史横幅；单一真值生成防 CRLF；坏 SHA/链接/绝对路径清理；每条“已通过”写 commit、ZIP、测试命令、环境。

## 5. Top 10 下一步（按顺序）

1. 关闭 Studio `simulate_script` 的 vm 逃逸 / 取消 `readOnlyHint`，加回归。
2. 不要搬已发布 `v3.0.0` tag。保留它；从 final HEAD 重发 `v3.0.1`（先修好第 3 项），或在你能接受的范围内明确撤回/重建（会改变既有 tag，需明确批准）。
3. 解决 NoiseField 同 version content-hash 兼容：bump 数据版本+保留旧包/迁移，或按明确规则重做锁校验；禁止同 version 换内容。
4. 决定并如实写下 Core/Host 边界：要么继续把 Core 50 个 patch 迁 Host（大改），要么把“游戏更新只改 Host/无游戏耦合”降为“Core 仍有 r150 编辑/存储耦合”的限缩承诺；同一问题涉及 Host ABI 冻结和 `Native` 分级。
5. 补 `/当前 HEAD` 的隔离实机证据（9 场景报告+screenshots 或只声明实测范围），并修复 ApplyNativeMask 的 mask 外回漏、alpha mask tag/ cutoff 问题。
6. 把四类对象补齐（且给出真实 fixture）：`DecorationParams`/`ChartEventPalette`/参数面板/Studio 校验 nativeType；否则暂撤“四类可用”宣传。
7. 加回迁移备份/回滚，修 double-token/真实图片名/缺包 UID 的反例；将真实保存→重开→导出→复制/撤销/缺包测试纳入 gate。
8. 修 Studio 门禁 CRLF、AI/Studio 的 Host API 缺失（`PEV.Host.ADOFAI` 引用与声明进规范/编译工程），并同步文档版本/链接/旧 hash 横幅。
9. 补发布工程：CHANGELOG/支持矩阵/EOL/安全政策/CI/确定性构建/SBOM/许可 notices。
10. 重写 `FINAL-LTS-VERDICT` 与 README/FINAL：当前应写“3.0.0 RC/里程碑，带已知阻断项，非社区 LTS”，不要写“无条件 GO”。等 1–9 关闭后再重新签发。

## 6. 我确认仍然优秀的部分

- 105/105 Core 无头、17/17 Python 工具链、497/497 Contracts v2 ABI、0 warning / 0 error 的 Core/Host/4 原生事件/Studio 构建，均可复现。
- 当前 Release 的 10 个资产内部自洽（`SHA256SUMS` 九项匹配，GitHub digest 一致，ZIP CRC 正常，Core ZIP 唯一 Host，事件 runtime 只含自己 DLL）。
- 路径穿越/ZIP bomb/符号链接防护认真；未发现密钥、遥测或成年人游戏运行时 HTTP。
- `pev3` 正常单 token 主路径、旧 `pev2` 解析、普通导出/保存/信任回滚的测试基础扎实。  
这使 3.0 是一个很好的**可修复 RC**；它还不是你描述的那种可向社区永久承诺的 LTS。
