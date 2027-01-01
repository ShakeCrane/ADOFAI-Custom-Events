# 2027-01-06 当前候选 u（A8DD0FA0）的隔离实机证据

对象：`D:\Project\ADOFAI-Custom-Events`。源码/模板 `aae3b30`（含 `6c52be0` 参数类型兼容、`9f1a11d` MCP 提示词安全、`3b9ba78` + `aae3b30` 导出作用域修复）；本目录仅记录证据，后续提交不改变构建哈希。  
候选：`PEV.Core-3.0.0.zip` SHA-256 **`A8DD0FA05890C191D1BE74CF42F5396E66FAF510DD4629419E9EF6B9FF188334`**，`PEV.Studio-3.0.0.zip` SHA-256 **`4084456C6882AE9BBF645737A2D3B70B8C40D72A6E758A0590C0DBAD1269BD01`**。完整 9 个构件哈希见 [release-SHA256SUMS.txt](./release-SHA256SUMS.txt)。

本候选由新的单入口 `tools/build_release.py` 构建：提交前构建到 `D:\Project\pev-ingame-candidate-20270106u`；提交后以 `--replace` 重建 `dist/release-3.0.0`，Core ZIP、Studio ZIP、全部事件包与 SHA256SUMS 与候选目录逐文件相同。构建日志见 [candidate-build.txt](./candidate-build.txt)。旧候选 `D8D25FE8`（第二轮审计对象）的日志与数值保存在 Git 历史（`eedcf07` 之前）。

## 结果（本目录可复验）

- `compat/*.txt`：`tools/test_game.ps1` 在一次性游戏副本上的 9 个模式全部 `START … DONE`，退出码 0。
- `noise-mask/all-loaded.txt` 与 `.log`：7 包 / 8 个官方事件全部注册；`DONE`。
- `noise-mask/all-roundtrip.txt` 与 `.log`：8 个事件插入 → 保存 → 重开 → 逐个存活 → 导出 `main.adofai` + 7 个事件包，`DONE`。保存谱与导出谱分别为 `all-roundtrip-level.adofai`、`all-roundtrip-export-main.adofai`。
- `noise-mask/native-families.txt`：AddText / AddParticle / AddObject 的自定义参数 key 注入真实 `GCS.levelEventsInfo`，`DONE`。
- `noise-mask/star-mask-inside.txt` / `star-mask-outside.txt` 与 PNG：两个遮罩场景 `DONE`。三份含遮罩的报告均输出 `alpha_shape=96x91 uv=(0.06, 0.13, 0.88, 0.84)`，对应 `*-alpha.png` 为本次重新生成的 alpha 栅格。
- **shader WARN 已消除**：本轮修复让 `ExportScope` 显式声明 `scope.export-only`，BlackHole / ColorGrading / NoiseField 三个官方模块在导出专用上下文跳过 bundle/GPU 初始化。`noise-mask/` 下 5 份原始 `.log` 均不再出现 `shader not found` / `shaders missing` / `fragment shader missing`（修复前见 `D8D25FE8` 日志记录）。

## 仍未覆盖 / 仍未闭合（重要）

- **没有真实 Inspector 点击/截图**，没有非默认参数的编辑器往返；`all-roundtrip` 的 8 个事件全部为 `"p":{}` 默认空参数，仅验证 Id 存活与导出文件名。
- `native-families` 只证明 AddText / AddParticle / AddObject 的自定义参数 key 存在于真实元数据表；**没有实际创建这三类的原生行、保存重开或面板/视觉验证**。官方 7 包目前仍只用 AddDecoration 载体。
- NoiseField 实机默认走 legacy SpriteMask 路径；**没有** text mask、multi-tag 同层、不同 per-mask cutoff、glow/coast 外漏、非对称遮罩的像素断言。`test_noisefield_mask_contract.py` 是源码正则 + 手写 CPU 模型，不执行 HLSL。
- 旧 `rc.1` 谱面仍不受支持，其事件需要删除重加；没有真实旧 2.0/2.1 谱面的 `.pev3-migration.bak` 备份/恢复实机证据。
- Core 边界债务仍为 **33 个 C# 文件 / 12 个 `using ADOFAI` / 7 个 `using UnityEngine` / 5 个 `using HarmonyLib` / 19 个 HarmonyPatch / 1 个 UMM**；原约第②条“内核绝对干净”仍未达成。
- TrustGate 仍为 DLL 集合 SHA-256 TOFU，撤销不会即时停止已加载模块；`simulate_script` 默认拒绝但 opt-in 后仍是完整宿主逃逸（已改为不被默认推荐，见 `9f1a11d`）；NoiseField/Video/脚本缺少全局资源上限。
- 没有真实 Unity 版本预检；`.pev3-migration.bak` 自动路径仍缺独立自动测试；诊断构建 `-Diagnostics` 仍无法编译。

因此 **`3.0.0` 仍不发布、不打 tag/Release**；上一版公开 `lts-2.1.0` / `v3.0.0-rc.1` 的旧行为与安全公告也尚未处理。
