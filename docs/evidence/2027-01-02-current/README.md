# 2027-01-02 当前候选 w 的隔离实机证据

对象：`D:\Project\ADOFAI-Custom-Events`。源码/模板提交 **`f6496e9`**（包含 `7b915e2` 参数类型边界、`2d0b865` Core 程序集版本、`2fead12`/`f6496e9` 规范与状态文档；`c67c4d0` 发布工具修复）。目录名使用实际采集日期 2027-01-02（Asia/Shanghai）。  
候选：`PEV.Core-3.0.0.zip` SHA-256 **`43B559C82B32F753F3BAB32A0C92832FDF317F4AA06D5FF943966D52F7B6F57E`**，`PEV.Studio-3.0.0.zip` SHA-256 **`151AC200E208CC021505554950B3290880407A5B7CB70233727D4DAC492101E7`**。全部 9 个构件哈希见 [release-SHA256SUMS.txt](./release-SHA256SUMS.txt)。构建日志见 [candidate-build.txt](./candidate-build.txt)。

从 `f6496e9` 全清 `src/**/bin,obj` 与事件 `runtime/*.dll` 后以 `tools/build_release.py` 构建到候选目录；随后用 `--replace` 重建 `dist/release-3.0.0`，Core ZIP、Studio ZIP、事件包与 `SHA256SUMS.txt` 与候选目录逐文件相同。旧候选 u（`A8DD0FA0`）的候选目录与构建证据已被本目录替换，历史在 Git 提交 `c2e03e0` 及其父提交中。

## 结果（本目录可复验）

- `compat/*.txt`：`tools/test_game.ps1` 在一次性游戏副本上的 9 个模式全部 `START … DONE`，退出码 0。实际游戏为 r152（`Assembly-CSharp` build `3e8c565`, 2026-12-20），不是此前文档误写的 r150。
- `noise-mask/all-loaded.txt` 与 `.log`：7 包 / 8 个官方事件全部注册；`DONE`。
- `noise-mask/all-roundtrip.txt` 与 `.log`：8 个事件插入 → 保存 → 重开 → 逐个存活 → 导出 `main.adofai` + 7 个事件包，`DONE`。保存谱与导出谱为 `all-roundtrip-level.adofai`、`all-roundtrip-export-main.adofai`。
- `noise-mask/native-families.txt` 与 `.log`：AddText / AddParticle / AddObject 的自定义 `probeParam` key 注入真实 `GCS.levelEventsInfo`，`DONE`。
- `noise-mask/star-mask-inside.txt` / `star-mask-outside.txt`、`.png`、`.log`：两个遮罩场景 `DONE`。三份含遮罩的报告输出 `alpha_shape=96x91 uv=(0.06, 0.13, 0.88, 0.84)`，无 `alpha_dump_error`。
- **shader WARN**：本目录 `noise-mask/` 下 5 份原始 `.log` 均不含 `shader not found` / `shaders missing` / `fragment shader missing`（由 `scope.export-only` 修复，见 `3b9ba78`）。这只说明导出只读上下文不再打印误导性告警，**不证明 live GPU 着色成功**。
- **alpha PNG 说明**：`*-alpha.png` 是 `DumpAlphaShape` 重新生成的 96×91 缓存目标星形栅格，覆盖值写在 RGB 灰度、alpha 通道恒 255；三份（`all-loaded`、inside、outside）完全相同。它们不是透明遮罩图、不是最终 mask 合成，也不证明 inside/outside 遮罩效果；inside/outside 截图有可见差异但没有自动像素阈值断言。

## 仍未覆盖 / 仍未闭合（重要）

- **没有真实 Inspector 点击/截图**，没有非默认参数的编辑器往返；`all-roundtrip` 的 8 个事件全部为 `"p":{}` 默认空参数，重开只检查 `LevelStorage.TryGetData` 的 Id 存活（placeholder 也可能保留 Id），导出只查文件名。官方 7 包仍全部只用 AddDecoration 载体。
- `native-families` 只证明三个合成事件的 `probeParam` key 存在；**没有实际创建 AddText/AddParticle/AddObject 行、编辑、撤销、保存重开、面板/视觉验证**。参数类型修复的新回归 `NF06` 仍是 headless 合成元数据测试（通过 `FormatterServices` 构造 `PropertyInfo`，没有调用真实游戏构造器）；当前证据没有覆盖 AddParticle `color:MinMaxGradient` 的实机行为。
- NoiseField 实机默认走 legacy SpriteMask 路径；**没有** text mask、multi-tag 同层、不同 per-mask cutoff、glow/coast 外漏、非对称遮罩的像素断言。`test_noisefield_mask_contract.py` 是源码正则 + 手写 CPU 模型，不执行 HLSL。
- compat 的 `before/after.sha256` 前两项是候选 Core/Contracts DLL 哈希，后七项是 `dist/release-2.0.0` 的旧事件包哈希；它证明候选 Core 与旧包/旧谱兼容，不证明当前七个事件包被 compat 九模式加载。compat 原始 `.log`、保存谱与 `.adozip` 未进入 Git（仅报告/PNG/哈希入库）。NoiseProbe 原始日志已入库，但日志只记录版本/路径，不记录候选 DLL SHA-256；候选绑定依赖 `release-SHA256SUMS.txt`、构建日志与实机原件时间线。
- 旧 `rc.1` 谱面仍不受支持，需删除重加事件；没有真实旧 2.0/2.1 锁谱的 `.pev3-migration.bak` 自动/恢复实机证据。
- Core 边界债务仍为 **33 个 C# 文件 / 12 个 `using ADOFAI` / 7 个 `using UnityEngine` / 5 个 `using HarmonyLib` / 19 个 HarmonyPatch / 1 个 UMM**；原约第②条“内核绝对干净”仍未达成。
- TrustGate 仍为 runtime DLL 集合 TOFU 且撤销不即时停模块；`simulate_script` 默认拒绝但 opt-in 后仍是完整宿主逃逸；NoiseField/Video/脚本缺少全局资源上限；没有游戏版本预检；`-Diagnostics` 旧套件仍无法编译。
- 公共旧资产：GitHub Latest 仍是 `lts-2.1.0`，它和 `v3.0.0-rc.1` 都带旧版默认启用的 `simulate_script`，尚未下架/公告；4 个官方原生包旧 AssemblySha 与全部旧内容指纹在兼容白名单，但 rc.1 的七包不在。
- Studio `buildNative` 仍不引用 `PEV.Host.ADOFAI`，AI 规范缺 Host API/HOWTO；CI 只跑 Studio 测试与 JS API；无 SBOM/签名/provenance/Release 自动化。

因此 **`3.0.0` 仍不发布、不打 tag/Release、不称 LTS**。
