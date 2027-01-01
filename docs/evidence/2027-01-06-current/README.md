# 2027-01-06 候选 D8D25FE8 的隔离实机证据

对象：`D:\Project\ADOFAI-Custom-Events`。源码 `0a33b09` + 构建身份修复 `9c4800f`；模板 `31c2739`（模板提交后重建仍同哈希）。  
候选：`PEV.Core-3.0.0.zip` SHA-256 **`D8D25FE8904D70C7F602FEFE552C9F0589C96D79714395A44995F846E59FC7C5`**。  
该候选在两次全清重建、且模板提交使 HEAD 前进后再次干净重建，哈希仍相同——`IncludeSourceRevisionInInformationalVersion=false` 已生效，LF 属性已统一。7 个事件包与 `template-events` 一致。  
旧 `2027-01-01`/`01-02`/`01-05` 证据目录均已被本目录取代。

## 结果

- `compat/*.txt`：`tools/test_game.ps1` 9 个模式全部 `DONE`，退出码 0。
- `noise-mask/all-loaded.txt`：7 包 / 8 事件全注册；`DONE`。
- `noise-mask/all-roundtrip.txt`：8 事件插入→保存→重开→存活→导出，`DONE`；谱面在 `level.adofai` / `all-roundtrip-export-main.adofai`。
- `noise-mask/native-families.txt`：AddText / AddParticle / AddObject 的 metadata key 注入；`DONE`。
- `noise-mask/star-mask-inside.txt` / `star-mask-outside.txt` 与 PNG：两个 mask 场景 `DONE`；**alpha dump 已修复**，三份含 mask 的报告重新出现 `alpha_shape=96x91 uv=(0.06, 0.13, 0.88, 0.84)`（此前 01-05 因 EditorPreviewHost 迁 Host 而 TypeLoad 错误）。

## 仍未闭合（重要）

- all-roundtrip 的**原始日志**（未纳入本目录，可看 `D:\Project\pev-noise-evidence-20270106\all-roundtrip.log`）仍出现三条 WARN：
  `ColorGrading shader not found in assets/color-grading.bundle`、`NoiseField compute or shaders missing from assets/noise-field.bundle`、`BlackHole fragment shader missing from assets/blackhole.bundle`。旧候选也有；需查明是重开生命周期还是包内容问题，当前不能算通过。
- 没有真实 Inspector 点击/截图、没有非默认参数往返、没有逐事件视觉/遮罩像素断言（text/multi/tag/cutoff/glow 外漏），未证明 AddText/Particle/Object 实际创建/保存/重开。
- Core 边界债务 33 文件 / 12 `using ADOFAI` / 7 Unity / 5 Harmony / 19 HarmonyPatch；第②条未完结。`3.0.0` 不发布。
