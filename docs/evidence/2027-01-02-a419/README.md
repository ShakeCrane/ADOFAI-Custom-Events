# 2027-01-02 干净重建候选 A419B828 的隔离实机证据（历史；已被当前 2027-01-02-current 取代）

> **已被取代：** 本目录是 Host 大迁移前候选 `A419B828` 的证据；当前候选见
> [../2027-01-02-current/README.md](../2027-01-02-current/README.md)。

对象：`D:\Project\ADOFAI-Custom-Events`，产品源码 `ed05dfb`（之后 `28a9884` 只同步模板，`src` 未变）。  
候选：`PEV.Core-3.0.0.zip` SHA-256 **`A419B8282A7381E32CDD4CE4656DFCE75819E3B88D931AFBB373362A6AF4FC7B`**。  
两次全清 `src/**/bin,obj` 与事件 runtime DLL 的干净重建得到同一 ZIP；7 个事件包与提交的 `template-events` 一致。详细构建日志：[candidate-build.txt](./candidate-build.txt)。

## 实机方法

- 游戏：`D:\Program Files (x86)\Steam\steamapps\common\A Dance of Fire and Ice`，Windows x64，Unity 6000.3.25f1。
- `tools/test_game.ps1` 在一次性 `%TEMP%\PEV-*` 游戏副本上运行 9 个模式；`PEV.NoiseProbe` 在一次性副本上运行 5 个模式。
- 输出原目录：`D:\Project\pev-ingame-evidence-20270104`、`D:\Project\pev-noise-evidence-20270104`；证据副本在本目录。
- 没有修改真实 `Mods\` 或玩家谱面。

## 结果

- `compat/*.txt`：9 个模式 `vanilla`、`vanilla-return`、`core`、`return`、`save`、`world`、`create`、`absent`、`restore` 全部 `DONE`，`test_game.ps1` 退出码 0。
- `noise-mask/all-loaded.txt`：当前 7 包 / 8 个官方事件全部 `PASS registered`，NoiseField 行插入/参数更新，`DONE`。
- `noise-mask/all-roundtrip.txt`：8 个事件全部 `added`，保存 `saved_len`，重开后 8 个 `PASS roundtrip reloaded ...`，`PASS roundtrip export produced files`；导出含 `main.adofai` 与 7 个 `.event`，`DONE`。保存谱在 `all-roundtrip.adofai`，导出谱在 `all-roundtrip-export-main.adofai`。
- `noise-mask/native-families.txt`：测试包的 AddText / AddParticle / AddObject 三个自定义参数 key 都在真实编辑器 `GCS.levelEventsInfo` 中 `present=true`，`DONE`。
- `noise-mask/star-mask-inside.txt` / `star-mask-outside.txt`：两个遮罩场景 `DONE`，截图 `star-mask-inside.png` / `star-mask-outside.png`。

## 仍未覆盖

- 没有真实 Inspector 控件渲染/点击/截图，也没有逐个事件的运行时视觉核对。
- NoiseProbe 只跑了星形 + 单圆形 SpriteMask 的 inside/outside；**没有像素级断言**，未覆盖 text mask、多实例 per-target-tag、多个不同 alphaCutoff、位移/glow 外漏。
- `all-roundtrip` 插入的是默认参数事件（保存谱面载荷为默认/空）；它证明当前 7 包 8 事件可同时加载、插入、保存、重开、存活与导出，不证明所有参数/变换/复制/撤销语义。
- 本轮证据只覆盖新候选 `A419B828`；旧 `2027-01-01-current` 目录（824E 候选）已被本目录取代，历史保留。
