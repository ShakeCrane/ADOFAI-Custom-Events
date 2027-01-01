# PEV Known Issues（更新至 2027-01-02）

本页是 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md) 的辅助状态说明，不是新契约，也不增加任何接口。审计与证据入口：[独立第三方审计](./THIRD-PARTY-AUDIT-2027-01-01.md)、[当前候选 y 实机证据](./evidence/2027-01-02-current/README.md)。

## 当前状态：候选可复现，但 **3.0.0 / LTS 尚未发布**

- **当前候选 y**：`50592FF21D7E705EC8B827A0DAAAF64C109E4649F50BFAD5CC2CC6BBE92146CC`（Core ZIP）、Studio `BD3FA94FAD13353C38294BDAF216D169A648B637368DECBE6ACFCA9285B5C9B5`；7 个事件包与 `template-events/` 一致，完整 9 个构件及校验和见 [当前证据](./evidence/2027-01-02-current/README.md)。旧候选 `D8D25FE8`、`A8DD0FA0`、`w`、`x` 的构建与实机记录保留在 Git 历史中。
- **复现**：`IncludeSourceRevisionInInformationalVersion=false` + 全仓文本 LF 后，两次全清重建、模板/源码提交后重建、`build_release.py --replace` 重建均得到同一套哈希。`D8D25FE8` 与 `A8DD0FA0` 是不同源码的候选，不是同一构建。
- **完整发布入口**：`python tools/build_release.py --game-dir <game>` 在暂存目录产出 Core ZIP、Studio ZIP、7 个事件包与 `SHA256SUMS.txt`（共 9 个构件）；校验 Studio ZIP 为单一 `PEV.Studio/` 根、内嵌 7 个模板与刚构建事件逐字节相同、内嵌 AI 规范逐字节相同、README/许可证/打包脚本存在，含 npm + 第三方 notices。已跟踪/未跟踪工作树有改动时默认拒绝构建（`--allow-dirty` 仅用于本地非发布候选，并打印“非 release-ready”）。`--out` 非空默认拒绝；`--replace` 只允许恰好名为 `dist/release-<version>` 且内容全部是本项目已知发布构件的目录，采用旧目录改名备份→新目录就位→清理备份，失败回滚；替换前按路径/类型/大小/SHA-256 校验目录未被并发改动。`--sync-templates` 失败时恢复被改写的模板与生成的 AI 文档；成功但发生同步时输出提示提交后从干净树重建，不宣称 release-ready。需要先 `python tools/restore_dependencies.py` 与 `cd studio && npm ci`。
- **本地旧产物**：已撤回的旧 `dist/release-3.0.0`（`4286362A…` Core / `034930FD…` Studio）被隔离到 `dist/withdrawn/release-3.0.0-20261231/`（不进 Git）；`dist/release-3.0.0` 现由当前源码重建为候选 **y**。GitHub 上仍只有旧 `v3.0.0-rc.1` 预发布，无 `v3.0.0` tag/Release；`releases/latest` 仍是 `lts-2.1.0`。
- **当前门禁（本机独立复跑）**：Core **116/116**（从仓库根运行；干净 clone 需先构建事件 DLL 才能跑完整 Python 17）；Python **17/17**（构建后；未构建的干净 clone 会因缺少 `runtime/*.dll` 有 2 个用例失败）；NoiseField mask 合约 **8/8**；Studio 带 `ADOFAI_GAME_DIR` **72/72**，不带时为 70 pass / 2 skip 视环境（原生构建两例跳过）；Contracts v2 **497** / v3 **621**；Host **762**（含头部摘要）；JS `pev.*` **21 signatures + 9 callbacks**；Core 边界债务工具口径（排除 Diagnostics）`files=33, adofai_files=12, unity_files=7, harmony_files=5, umm_files=1, harmony_patch_markers=19`；含 `Diagnostics/` 的全部 tracked Core C# 实为 **37 文件 / 16 `using ADOFAI` / 10 `using UnityEngine` / 7 `using HarmonyLib` / 19 HarmonyPatch**（只表示未增加，不代表零耦合）。
- **当前候选实机**：`tools/test_game.ps1` 9 模式全部 DONE；NoiseProbe `all-loaded` / `all-roundtrip` / `native-families` / `star-mask-inside` / `star-mask-outside` 全部 DONE；alpha dump 恢复 `96x91`；修复后 5 份原始日志均无 shader/bundle WARN。实际游戏为 r152（`3e8c565`, 2026-12-20）；当前文档已统一声明 r152。`*-alpha.png` 是 RGB 灰度目标形状图（alpha 恒 255），不是遮罩合成证据。

## 已修复（相对 2027-01-01 记录）

- `simulate_script` 默认拒绝执行；工具注解改为非只读/破坏性；MCP instructions、`design_event`、`audit_event` 与 AI 规范/llms 不再把它当常规或必须步骤，明确只有人类可为自写/已审计脚本显式设 `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1`；新增默认拒绝回归测试（Studio 72 项）。
- AddParticle `color` 默认值不再写字符串到 `MinMaxGradient`；`DecorationParams` 的原生透传按真实 `PropertyInfo.type` 校验，声明类型不兼容时改为带命名空间的专属键；`ParamCoercion.TryParameter` 以宿主类型为准并拒绝不兼容声明。运行时 manifest 参数类型白名单只接受文档 14 类与 `Enum:`（旧 `Text` 别名兼容）；`LongString` 正确映射为宿主 `PropertyInfo` 的 `"Text"` 键；`File` 必带 `fileType`（缺省 Audio）；显式 `Enum:<Name>` 在解析期解析（短名/别名/部分程序集限定/AQN），并通过 `HostEnumQualifiedName` 把规范化 AQN 写入宿主 PropertyInfo 字典；默认值只接受精确成员名或整型已定义值，缺失默认仅在 0 已定义时规范化为成员名，非法成员/数字字符串/浮点/组合被拒；回退 options 在解析期用 `ValidOptions` 校验。显式 `type:"MinMaxGradient"` 不再能绕过字符串校验。`scope.export-only` 在 required/optional 中均被 Core、Studio、pack_event 拒绝（pack 的 bytes 比较已修）；Studio `validate` 对未知参数类型改为 error 并接受旧 `Text`。`NF06` 与 116 项 Core 测试、72 项 Studio 测试（单次）通过；Core/Studio 计时测试存在冷启动/高负载偶发超时，72/72 非确定性门禁。
- 导出时三个官方原生模块因只读 `ExportScope` 不提供 live bundle 而打印的误导性 shader WARN：现在 `ExportScope` 显式声明 `scope.export-only` 能力，BlackHole/ColorGrading/NoiseField 的 `Initialize` 据此跳过 bundle/GPU 加载；运行时不受影响。
- Studio ZIP 已改为单根、无目录项、含 109 个第三方 notices（3 个顶层 + 106 个 npm），内嵌模板/AI 规范/许可证为当前构建；`studio/build.mjs` 构建结束或失败时清理 `studio/dist/build-*` 暂存目录。
- 四语 README 安装/构建步骤补上 Node.js 22.18+/npm、`npm ci`、完整产物集与校验和，统一 Python 3.11+ 与实测 r152；明确 `v3.0.0` 尚未发布、旧缓存/撤回包不可用，`v3.0.0-rc.1` 包括旧谱在内均不受支持需删除重加，旧 `Latest lts-2.1.0` 带旧默认-on `simulate_script` 风险。`SUPPORTED.md`、`SECURITY.md` 同步纠正“没有已发布 LTS”与 GitHub Latest 的矛盾；历史证据目录改为实际日期/候选标识；`LTS-DECISION`/`CORE-BASELINE`/`V2.2-HOST-AUDIT` 不再把撤回文档当日前依据；`PEV.Core` 程序集/文件版本改为 `3.0.0.0`；`package-lock.json` 根版本改为 `3.0.0`。
- 保留的旧修复：`legacyContentSha256V1` 白名单旧锁兼容、NoiseField 最终裁剪/per-mask cutoff/per-target tag、v2→v3 自动备份代码、双根/notices、alpha dump 反射修复、Host 基线摘要校验、全仓 LF 与提交号隔离。

## 仍未闭合的发布阻断项

- **原约第②条未达成**：Core 仍直接引用游戏/Unity/Harmony/UMM（排除 Diagnostics 的 33 文件/12 ADOFAI/7 Unity/5 Harmony；含 Diagnostics 全部 tracked 为 37/16/10/7，19 个 HarmonyPatch）；`csproj` 仍引用游戏程序集；Host/Core 仍有 `InternalsVisibleTo` 与内部 API 反向依赖；`tools/check_core_boundary.py` 的 using 口径不是“零游戏耦合”证明。
- **真实 UI/原生体验证据不足**：没有真实 Inspector 点击/截图；`all-roundtrip` 的 8 个事件全是默认空参数，只验证 Id 存活与导出；官方 7 包仍只用 AddDecoration 载体；AddText/AddParticle/AddObject 只验证 metadata key 注入，未实际创建/保存重开/视觉验证。
- **NoiseField GPU/像素证据不足**：实机走 legacy SpriteMask；缺 text mask、multi-tag 同层、双 cutoff、glow/coast 外漏、非对称 mask 的像素断言；`test_noisefield_mask_contract.py` 是源码正则 + 手写 CPU 模型，不执行 HLSL。
- **旧锁/迁移/rc.1**：V3-09/V3-10 仍是合成 64-hex；无真实旧 2.0/2.1 旧锁谱实机、无真实 `.pev3-migration.bak` 自动/实机验证；`v3.0.0-rc.1` 的 7 包指纹不在当前兼容白名单，用它保存过的谱面升级后事件会失去绑定，需删除重加；**`v3.0.0-rc.1` 是历史预发布、不受支持**。
- **安全/信任残余**：`simulate_script` opt-in 后仍是完整宿主逃逸（默认拒绝有效，但 `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1` 不是安全边界）；TrustGate 仍只绑定 runtime DLL 集合哈希（TOFU），不覆盖脚本/素材/入口；撤销不会即时停止当前已加载模块；无游戏版本预检；Harmony 冲突/回滚只靠代码路径，无自动测试。GitHub 公开的 `lts-2.1.0`（当前 Latest）与 `v3.0.0-rc.1` 资产仍带旧版默认-on 的 `simulate_script`，属于公开面风险，未处理。
- **资源无全局上限**：脚本每引擎 32 MiB、32 引擎可叠到约 1 GiB/最坏 1.6 s 每帧；NoiseField 的层按排序/tag 组合增长且每层多张 RT（无全局层数/VRAM 预算）；Video 实例 RT 与 FFmpeg 并发无上限、缓存无淘汰。尚无超限实测回归。
- **原生构建/规范缺口**：Studio `buildNative` 只自动引用 Contracts+UnityEngine，不引用 `PEV.Host.ADOFAI`，无法直接编译依赖 Host 的官方原生事件；AI/LLM 规范缺 Host API/HOWTO。Contract/changelog 已补记 `legacyContentSha256V1`、`legacyAssemblySha256V1`、`scope.export-only`、r152、Host 762、Contract/ABI 版本映射；AI 规范已补记 legacy 字段、`scope.export-only`、参数类型白名单/LongString/File/Enum 规则与导出器约定（不含 r152/762 映射表）；仍需让 `buildNative` 能编译至少一个依赖 Host 的官方事件并补 Host API/HOWTO。
- **CI 与发布治理**：GitHub Actions 只跑 `npm ci` → `npm test`（无游戏目录，70 pass/2 skip）→ `check_script_api.py`；不跑 Core 116、Python 17、mask 8、Contracts/Host ABI、Studio 构建/ZIP、完整 `build_release` 或实机。无 SBOM、签名、provenance/attestation、发布自动化；`main` 无分支保护；Actions 可移动 tag 未 SHA-pin。Core/Studio 计时测试（25ms/50ms 预算）在冷启动或高负载下会出现偶发超时失败，需稳定化。候选 y 的第 1 次 `test_game` 在 `create` 报告 DONE 后发生 UnityPlayer 退出期崩溃（非零退出码），第 2 次通过 9 模式；已记入当前证据 README，尚不能排除实机烟测偶发不稳定。
- **诊断/测试夹具**：`-Diagnostics` 旧套件因 `PEV.Bridge`/`PEV.Output` 已迁走仍编译失败（CS0234 ×3），`V2Harness` 把 CoreVersion 写死 2.1.0；Core 测试对 cwd/8.3 短路径敏感；`NF06`/NF02 等仍用合成 `PropertyInfo`，未覆盖真实游戏 `PropertyInfo` 构造器或实机 `AddParticle.color:MinMaxGradient`/`LongString`/显式枚举透传；`scope.export-only` 的跳过分支只由实机日志间接验证，缺专门自动测试。旧 `2027-01-01-current` / `2027-01-02-a419` / `2027-01-02-06a44de2` 是历史目录。
- **文档/证据债务**：历史文档与当前证据（README、构建日志、实机日志/报告）含本机盘符/用户名/`Administrator`；证据归档内部路径仍使用 `…20270106y` 作为运行标签而非目录日期；compat 原始日志/谱面/adozip 未入库；证据日志只记版本不记候选 DLL 哈希；`LTS-VERIFICATION.md` 历史链接有 5 个失效（已声明历史）；AI 规范含 `scope.export-only`/参数类型/版本映射但缺 Host API/HOWTO；`CHANGELOG.md` 与 `CONTRACT-CHANGELOG.md` 已在 Unreleased/追加条目中修正旧 717/测试计数，未改写已发布历史节。
- **承诺/设计边界（需主创决策）**：官方 [NoiseField manifest](../src/Events/NoiseField.event/manifest.json) 仍 `hideNative:["blendMode"]`，与原约③“原生能力一个不少”冲突或需明确豁免；`legacyContentSha256V1`/`legacyAssemblySha256V1` 为包自报旧锁白名单，未绑定来源/签名，安全上可被同 `packageId` 包自证；`v3.0.0-rc.1` 旧谱不支持（SemVer 预发布可允许，但原约“老事件永不重写”需主创裁决）；`SUPPORTED.md` 仍为 provisional，无生效的 LTS 支持窗口/EOL/安全响应 SLA、第二维护人/发布托管与支持期承诺。

## 已撤销

- 2026-12-31 的 `v3.0.0` 正式 Release。其资产元数据留档于独立审计；不得再指向它作为当前发行。
