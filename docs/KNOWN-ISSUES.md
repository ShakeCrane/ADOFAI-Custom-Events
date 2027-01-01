# PEV Known Issues（更新至 2027-01-06）

本页是 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md) 的辅助状态说明，不是新契约，也不增加任何接口。审计与证据入口：[独立第三方审计](./THIRD-PARTY-AUDIT-2027-01-01.md)、[当前候选 u 实机证据](./evidence/2027-01-06-current/README.md)。

## 当前状态：候选可复现，但 **3.0.0 / LTS 尚未发布**

- **当前候选 u**：`A8DD0FA05890C191D1BE74CF42F5396E66FAF510DD4629419E9EF6B9FF188334`（Core ZIP）、Studio `4084456C6882AE9BBF645737A2D3B70B8C40D72A6E758A0590C0DBAD1269BD01`；7 个事件包与 `template-events/` 一致，完整 9 个构件及校验和见 [当前证据](./evidence/2027-01-06-current/README.md)。旧候选 `D8D25FE8` 的构建与实机记录保留在 Git 历史中。
- **复现**：`IncludeSourceRevisionInInformationalVersion=false` + 全仓文本 LF 后，两次全清重建、模板/源码提交后重建、`build_release.py --replace` 重建均得到同一套哈希。`D8D25FE8` 与 `A8DD0FA0` 是不同源码的候选，不是同一构建。
- **完整发布入口**：`python tools/build_release.py --game-dir <game>` 在暂存目录产出 Core ZIP、Studio ZIP、7 个事件包与 `SHA256SUMS.txt`（共 9 个构件）；校验 Studio ZIP 为单一 `PEV.Studio/` 根、内嵌 7 个模板与刚构建事件逐字节相同，内嵌 AI 规范/README 为当前文件，含 npm + 第三方 notices。`--out` 非空默认拒绝，`--replace` 仅在暂存构建全部成功后才整体替换。需要先 `cd studio && npm ci`。
- **本地旧产物**：已撤回的旧 `dist/release-3.0.0`（`4286362A…` Core / `034930FD…` Studio）被隔离到 `dist/withdrawn/release-3.0.0-20261231/`（不进 Git）；`dist/release-3.0.0` 现由当前源码重建为 u。GitHub 上仍只有旧 `v3.0.0-rc.1` 预发布，无 `v3.0.0` tag/Release；`releases/latest` 仍是 `lts-2.1.0`。
- **当前门禁（本机独立复跑）**：Core **115/115**（从仓库根运行）；Python **17/17**；NoiseField mask 合约 **8/8**；Studio 带 `ADOFAI_GAME_DIR` **71/71**，不带时 **69 pass / 2 skip**；Contracts v2 **497** / v3 **621**；Host **762**（含头部摘要）；JS `pev.*` **21 signatures + 9 callbacks**；Core 边界债务 `files=33, adofai_files=12, unity_files=7, harmony_files=5, umm_files=1, harmony_patch_markers=19`（只表示未增加，不代表零耦合）。
- **当前候选实机**：`tools/test_game.ps1` 9 模式全部 DONE；NoiseProbe `all-loaded` / `all-roundtrip` / `native-families` / `star-mask-inside` / `star-mask-outside` 全部 DONE；alpha dump 恢复 `96x91`；修复后 5 份原始日志均无 shader/bundle WARN。

## 已修复（相对 2027-01-01 记录）

- `simulate_script` 默认拒绝执行；工具注解改为非只读/破坏性；MCP instructions、`design_event`、`audit_event` 与 AI 规范/llms 不再把它当常规或必须步骤，明确只有人类可为自写/已审计脚本显式设 `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1`；新增默认拒绝回归测试（Studio 71 项）。
- AddParticle `color` 默认值不再写字符串到 `MinMaxGradient`；`DecorationParams` 的原生透传现在按真实 `PropertyInfo.type` 校验，声明类型不兼容时改为带命名空间的专属键；`ParamCoercion.TryParameter` 以宿主类型为准并拒绝不兼容的声明（例如字符串颜色不能写入 `MinMaxGradient`）。测试改用真实 `PropertyType`，不再把四家族元数据全伪装成 `String`。
- 导出时三个官方原生模块因只读 `ExportScope` 不提供 live bundle 而打印的误导性 shader WARN：现在 `ExportScope` 显式声明 `scope.export-only` 能力，BlackHole/ColorGrading/NoiseField 的 `Initialize` 据此跳过 bundle/GPU 加载；运行时不受影响。
- Studio ZIP 已改为单根、无目录项、含 109 个第三方 notices（3 个顶层 + 106 个 npm），内嵌模板/AI 规范/许可证为当前构建；`studio/build.mjs` 构建结束或失败时清理 `studio/dist/build-*` 暂存目录。
- 四语 README 安装/构建步骤补上 Node.js 22.18+/npm、`npm ci`、完整产物集与校验和，明确 `v3.0.0` 尚未发布、旧缓存/撤回包不可用。
- 保留的旧修复：`legacyContentSha256V1` 白名单旧锁兼容、NoiseField 最终裁剪/per-mask cutoff/per-target tag、v2→v3 自动备份代码、双根/notices、alpha dump 反射修复、Host 基线摘要校验、全仓 LF 与提交号隔离。

## 仍未闭合的发布阻断项

- **原约第②条未达成**：Core 仍直接引用游戏/Unity/Harmony/UMM（33 文件；12 `using ADOFAI`、7 `using UnityEngine`、5 `using HarmonyLib`、19 个 HarmonyPatch）；`csproj` 仍引用游戏程序集；Host/Core 仍有 `InternalsVisibleTo` 与内部 API 反向依赖；`tools/check_core_boundary.py` 的 using 口径不是“零游戏耦合”证明。
- **真实 UI/原生体验证据不足**：没有真实 Inspector 点击/截图；`all-roundtrip` 的 8 个事件全是默认空参数，只验证 Id 存活与导出；官方 7 包仍只用 AddDecoration 载体；AddText/AddParticle/AddObject 只验证 metadata key 注入，未实际创建/保存重开/视觉验证。
- **NoiseField GPU/像素证据不足**：实机走 legacy SpriteMask；缺 text mask、multi-tag 同层、双 cutoff、glow/coast 外漏、非对称 mask 的像素断言；`test_noisefield_mask_contract.py` 是源码正则 + 手写 CPU 模型，不执行 HLSL。
- **旧锁/迁移/rc.1**：V3-09/V3-10 仍是合成 64-hex；无真实旧 2.0/2.1 旧锁谱实机、无真实 `.pev3-migration.bak` 自动/实机验证；`v3.0.0-rc.1` 的 7 包指纹不在当前兼容白名单，用它保存过的谱面升级后事件会失去绑定，需删除重加；**`v3.0.0-rc.1` 是历史预发布、不受支持**。
- **安全/信任残余**：`simulate_script` opt-in 后仍是完整宿主逃逸（默认拒绝有效，但 `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1` 不是安全边界）；TrustGate 仍只绑定 runtime DLL 集合哈希（TOFU），不覆盖脚本/素材/入口；撤销不会即时停止当前已加载模块；无游戏版本预检；Harmony 冲突/回滚只靠代码路径，无自动测试。GitHub 公开的 `lts-2.1.0`（当前 Latest）与 `v3.0.0-rc.1` 资产仍带旧版默认-on 的 `simulate_script`，属于公开面风险，未处理。
- **资源无全局上限**：脚本每引擎 32 MiB、32 引擎可叠到约 1 GiB/最坏 1.6 s 每帧；NoiseField 的层按排序/tag 组合增长且每层多张 RT（无全局层数/VRAM 预算）；Video 实例 RT 与 FFmpeg 并发无上限、缓存无淘汰。尚无超限实测回归。
- **原生构建/规范缺口**：Studio `buildNative` 只自动引用 Contracts+UnityEngine，不引用 `PEV.Host.ADOFAI`，无法直接编译依赖 Host 的官方原生事件；AI/LLM 规范缺 Host API/HOWTO；`legacyAssemblySha256V1` 未写入 Contract/CHANGELOG/AI 规范；Host 762 等新门禁数字未纳入全部规范；Contract 1 vs 运行时 `ContractVersion=2`/ABI v2/程序集 2.0.0.0 无映射说明；`studio/package-lock.json` 根版本仍 0.1.0。
- **CI 与发布治理**：GitHub Actions 只跑 `npm ci` → `npm test`（无游戏目录，69 pass/2 skip）→ `check_script_api.py`；不跑 Core 115、Python 17、mask 8、Contracts/Host ABI、Studio 构建/ZIP、完整 `build_release` 或实机。无 SBOM、签名、provenance/attestation、发布自动化；`main` 无分支保护；Actions 可移动 tag 未 SHA-pin。
- **诊断/测试夹具**：`-Diagnostics` 旧套件因 `PEV.Bridge`/`PEV.Output` 已迁走仍编译失败（CS0234 ×3），`V2Harness` 把 CoreVersion 写死 2.1.0；Core 测试对 cwd/8.3 短路径敏感。旧 `2027-01-01-current` / `01-02-current` / `01-05-current` 目录是历史。
- **文档债务**：部分旧 LTS 文档仍指向已撤回的 FINAL/LTS-SPEC；证据目录日期为 2027-01-05/06 而实际采集为 2027-01-02；历史文档含本机盘符/用户名；`KNOWN-ISSUES` 以外的旧计数/表述未全部清理。

## 已撤销

- 2026-12-31 的 `v3.0.0` 正式 Release。其资产元数据留档于独立审计；不得再指向它作为当前发行。
