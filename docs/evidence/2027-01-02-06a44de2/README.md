# 2027-01-02 Host 迁移后候选 06A44DE2 的隔离实机证据（历史；已被当前 2027-01-02-current 取代）

> **已被取代：** 本目录的候选绑定 `c943f30`，此后构建身份/换行修复已让哈希稳定为 D8D25FE8。当前证据见
> [../2027-01-02-current/README.md](../2027-01-02-current/README.md)。

对象：`D:\Project\ADOFAI-Custom-Events`。产品源码 `c943f30`（Host 大迁移后）；`b3d0181` 仅同步模板。  
候选：`PEV.Core-3.0.0.zip` SHA-256 **`06A44DE209F993385E8983120D1F0E0317D01C7EBFA37A89720DA18395355AA7`**。  
该 ZIP 在两次全清 `src/**/bin,obj` 与事件 runtime DLL 后重建均为同一哈希；7 事件包与 `template-events` 一致。构建日志：[candidate-build.txt](./candidate-build.txt)。  
候选 `A419B828` 的历史证据位于 [../2027-01-02-a419/README.md](../2027-01-02-a419/README.md)。

## 结果

- `compat/*.txt`：`tools/test_game.ps1` 在一次性游戏副本上的 9 个模式全部 `DONE`，退出码 0。
- `noise-mask/all-loaded.txt`：当前 7 包 / 8 官方事件全部 `PASS registered`；`DONE`。
- `noise-mask/all-roundtrip.txt`：8 个事件全插入→保存→重开→逐个存活→导出 7 包 + main，`DONE`；保存/导出谱在 `level.adofai` / `all-roundtrip-export-main.adofai`。
- `noise-mask/native-families.txt`：AddText / AddParticle / AddObject 的自定义参数 key 都注入真实 `GCS.levelEventsInfo`，`DONE`。
- `noise-mask/star-mask-inside.txt` / `star-mask-outside.txt` 与 PNG：两个遮罩场景 `DONE`。

## 仍未覆盖

没有真实 Inspector 点击/截图、没有逐事件视觉核对、没有像素级 mask 断言（text/multi-tag/cutoff/glow 外漏）；`all-roundtrip` 只使用默认参数事件；`native-families` 只是 metadata key。Core 仍有 33 个 C# 文件，其中 12 个 `using ADOFAI`、7 个 `using UnityEngine`、5 个 `using HarmonyLib`；第②条未完结。`3.0.0` 不发布。
