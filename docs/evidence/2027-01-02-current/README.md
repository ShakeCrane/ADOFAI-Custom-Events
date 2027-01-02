# 2027-01-02 当前候选 ai 的隔离实机证据

对象：`D:\Project\ADOFAI-Custom-Events`。源码/模板/规范提交 **`c01ee4d`**（沙箱禁用 `Atomics`/`SharedArrayBuffer`，线程 CPU 预算每次约束回调读取并在调用返回后 `CheckFinal` 复核，12 并发 3 轮 36/36；Float 条件容差对齐宿主 `Mathf.Approximately`；skill 安装复制 AGPLv3 `LICENSE`、pack 补充凭据前缀、四语 README 实机范围限定与 skill/HOST/枚举示例文档修正；此前 `f4da48b` 的线程 CPU 预算、`62f4a26` 的数值条件按类型比较/group/invisible 门控/集合畸形拒绝/pack 精确过滤/显式 skill 白名单/AGPLv3/rc.1/skill 参考/HOST 许可口径/MCP locales 与 `cd40f30` 的 精装 README/skill/文档治理/owned Bool Enabled 等保留）。目录名为实际采集日期 2027-01-02（Asia/Shanghai）；原始日志里的 `…20270106ai` 是运行目录标签，不是采集日期。  
候选：`PEV.Core-3.0.0.zip` SHA-256 **`58D8CDE8D5F1C9C3C0E604108D73CBDB2E5843C45D2010F993C4B989792860E1`**，`PEV.Studio-3.0.0.zip` SHA-256 **`8107C59E20FC0617C653AE539B19BCE7AE464B661DE9F8D82DA100B01E73BDC2`**。全部 9 个构件哈希见 [release-SHA256SUMS.txt](./release-SHA256SUMS.txt)。构建日志见 [candidate-build.txt](./candidate-build.txt)。

从干净的 `c01ee4d` 以 `tools/build_release.py` 构建（构建器自动清理被忽略的 `bin/obj`、事件 `runtime` 与 `studio/dist`、从 lockfile `npm ci` 还原 `node_modules`、复核打包出的 Jint/Acornima SHA-256、Core/Studio notices 精确白名单、Studio 内嵌 host-enums.json/AI 规范/skill 显式白名单逐字节校验）到候选目录；随后用加固后的 `--replace` 重建 `dist/release-3.0.0`，Core ZIP、Studio ZIP（**136 项；skills 目录 9 个文件，含 README，`pev-event-creator` 自身 8 个**）、事件包与 `SHA256SUMS.txt` 与候选目录一致。构建前后工作树干净。旧候选 u/w/x/y/z/aa/ab/ac/ad/ae/af/ag/ah 的历史证据提交保留在 Git 历史；候选 v 只有外部构建、无历史证据提交；所有外部候选目录不在 Git 中。

## 结果（本目录可复验）

- `compat/*.txt`：`tools/test_game.ps1` 在一次性游戏副本上的 9 个模式全部 `START … DONE`；本次调用观察到的退出码 0 来自运行命令，归档报告文件本身不含退出码。实际游戏为 r152（`Assembly-CSharp` build `3e8c565`, 2026-12-20），UMM 0.33.0.0。候选 ai 本次首跑即通过 9 模式；**历史注意**：更早的候选 y 第 1 次 `test_game` 曾在 `create` 报告写完 `DONE` 后发生 UnityPlayer 退出期崩溃（非零退出码，日志在仓库外 `D:\Project\pev-ingame-evidence-20270106y\create.log`，未入库），重跑通过。该退出期崩溃根因仍未定位，不能因后续候选通过就视为关闭。
- `noise-mask/all-loaded.txt` 与 `.log`：7 包 / 8 个官方事件全部注册；官方含 `Enum:Ease`、`Choice`、`File` 的原生参数均成功发布（日志无 `publish failed` / 类型拒绝）；`DONE`。
- `noise-mask/all-roundtrip.txt` 与 `.log`：8 个事件插入 → 保存 → 重开 → 逐个存活 → 导出 `main.adofai` + 7 个事件包，`DONE`。保存谱与导出谱为 `all-roundtrip-level.adofai`、`all-roundtrip-export-main.adofai`。
- `noise-mask/native-families.txt` 与 `.log`：AddText / AddParticle / AddObject 的自定义 `probeParam` key 注入真实 `GCS.levelEventsInfo`，`DONE`。
- `noise-mask/star-mask-inside.txt` / `star-mask-outside.txt` 新增实机可见性：对 PEV 载体行，`decorationImage` 的 `CheckIfShown` 为 `True`；`maskingTarget` 在设置 `maskingType` 为原生显示条件 `Mask` 时 `shown_when_Mask=True`，在实际 `VisibleInside/OutsideMask` 下按原生条件为 `False`（原生 `showIf=maskingType=Mask`、`hideIf=maskingType=VisibleInsideMask`）。这说明宿主不再强制隐藏玩家字段；仍不等于真实 Inspector 点击/截图。
- `noise-mask/star-mask-inside.txt` / `star-mask-outside.txt`、`.png`、`.log`：两个遮罩场景 `DONE`。三份输出 alpha 的报告有 `alpha_shape=96x91 uv=(0.06, 0.13, 0.88, 0.84)`，无 `alpha_dump_error`。
- **shader WARN**：本目录 `noise-mask/` 下 5 份原始 `.log` 均不含 `shader not found` / `shaders missing` / `fragment shader missing`（由 `scope.export-only` 修复）。这只说明导出只读上下文不再打印误导性告警，**不证明 live GPU 着色成功**。
- **alpha PNG 说明**：`*-alpha.png` 是 `DumpAlphaShape` 重新生成的 96×91 缓存目标星形栅格，覆盖值写在 RGB 灰度、alpha 通道恒 255；三份（`all-loaded`、inside、outside）完全相同。它们不是透明遮罩图、不是最终 mask 合成，也不证明 inside/outside 遮罩效果；inside/outside 截图有可见差异但没有自动像素阈值断言。

## 仍未覆盖 / 仍未闭合（重要）

- **没有真实 Inspector 点击/截图**，没有非默认参数的编辑器往返；`all-roundtrip` 的 8 个事件全部为 `"p":{}` 默认空参数，实际谱面是 5 个 `EditorComment @PEV2` 动作载体 + 3 个 `AddDecoration` 装饰载体；重开只检查 `LevelStorage.TryGetData` 的 Id 存活（placeholder 也可能保留 Id），导出只查文件名。未验证 AddParticle/AddText/AddObject 真实落行。
- `native-families` 只证明三个合成事件的 `probeParam` key 存在；**没有实际创建 AddText/AddParticle/AddObject 行、编辑、撤销、保存重开、面板/视觉验证**。`NF06` 仍是 headless 合成 `PropertyInfo` 元数据测试（`FormatterServices`，未调用真实游戏构造器）；当前证据没有覆盖 AddParticle `color:MinMaxGradient`、`LongString`、整数/全限定 `Enum:` 默认值的实机行为。官方包实机只证明既有 `Choice`/`Enum:Ease`/`File(fileKind=Video)` 路径可用。
- NoiseField 实机默认走 legacy SpriteMask 路径；**没有** text mask、multi-tag 同层、不同 per-mask cutoff、glow/coast 外漏、非对称遮罩的像素断言。`test_noisefield_mask_contract.py` 是源码正则 + 手写 CPU 模型，不执行 HLSL。
- compat 的 `before/after.sha256` 前两项是候选 Core/Contracts DLL 哈希，后七项是 `dist/release-2.0.0` 的旧事件包哈希；它证明候选 Core 与旧包/旧谱兼容，不证明当前七个事件包被 compat 九模式加载。compat 原始 `.log`、保存谱与 `.adozip` 未进入 Git（仅报告/PNG/哈希入库）。NoiseProbe 原始日志已入库，但日志只记录版本/路径，不记录候选 DLL SHA-256；候选绑定依赖 `release-SHA256SUMS.txt`、构建日志、外部冻结副本与实机原件时间线。
- 旧 `rc.1` 谱面仍不受支持，需删除重加事件；没有真实旧 2.0/2.1 锁谱的 `.pev3-migration.bak` 自动/恢复实机证据。`legacyContentSha256V1`/`legacyAssemblySha256V1` 仍由包 manifest 自报，`Entry.Matches` 命中即接受，缺少来源/版本/DLL 绑定的独立校验；同一 `packageId` 的包可抄公开旧哈希自证旧锁兼容。
- Core 边界债务工具口径（排除 Diagnostics）为 **33 个 C# 文件 / 12 个 `using ADOFAI` / 7 个 `using UnityEngine` / 5 个 `using HarmonyLib` / 19 个 HarmonyPatch**；含 Diagnostics 全部 tracked 为 **37 / 16 / 10 / 7**。原约第②条“内核绝对干净”仍未达成。
- TrustGate 仍为 runtime DLL 集合 TOFU 且撤销不即时停模块；`simulate_script` 默认拒绝但 opt-in 后仍是完整宿主逃逸；NoiseField/Video/脚本缺少全局资源上限；没有游戏版本预检；`-Diagnostics` 旧套件仍无法编译；Core 脚本预算在 Windows 为线程 CPU 时间（12 并发 3 轮 36/36，单次约束读取+返回复核+禁止 `Atomics`/`SharedArrayBuffer`），非 Windows 回退与 Studio Node vm/测试超时仍为墙钟口径。
- 公共旧资产：GitHub Latest 仍是 `lts-2.1.0`，它和 `v3.0.0-rc.1` 都带旧版默认启用的 `simulate_script`，尚未下架/公告；4 个官方原生包旧 AssemblySha 与全部旧内容指纹在兼容白名单，但 rc.1 的七包不在。
- Studio `buildNative` 在已安装/已构建 Host DLL 时已会引用 `PEV.Host.ADOFAI`（手动探针编译成功），但仍未直接编译依赖 `PEV.EventSDK` helpers 的官方 NoiseField 全量源码；AI 规范缺完整 Host API/HOWTO；CI 只跑 Studio 测试与 JS API；无 SBOM/签名/provenance/Release 自动化。当前证据归档含本机绝对路径/用户名。

因此 **`3.0.0` 仍不发布、不打 tag/Release、不称 LTS**。
