# 2027-01-01 候选隔离实机证据（历史；已被当前 2027-01-02-current 取代）

> **已被取代：** 本目录是旧候选 `824E62C2…` 的证据，不能代表当前源码。新的干净重建候选
> `A419B828…` 的历史证据见 [../2027-01-02-a419/README.md](../2027-01-02-a419/README.md)，当前候选证据见 [../2027-01-02-current/README.md](../2027-01-02-current/README.md)。

对象：`D:\Project\ADOFAI-Custom-Events` `main = f2d5126`。  
游戏：`D:\Program Files (x86)\Steam\steamapps\common\A Dance of Fire and Ice`，Windows x64、Unity 6000.3.25f1、UMM。  
本轮用户已明确授权运行隔离游戏探针。所有探针只使用 `%TEMP%\PEV-*` 一次性游戏副本，输出在 `D:\Project\pev-ingame-*`，没有改真实 `Mods\` 或玩家谱面。运行后副本未保留在证据目录；报告与截图来自这些一次性副本。

## 构建

用 `tools/build_release.py --version 3.0.0 --game-dir <game> --out D:\Project\pev-ingame-candidate-20270101` 从当前 `main` 建出候选：

- `PEV.Core-3.0.0.zip` SHA-256 `824E62C2D6A519D2816433D225BE6CF67266CCE1956165B9785855322D785ECF`
- 构建日志：`candidate-build.log`（包含 Core/Host/7 包实际哈希）
- 该次构建通过了 Contracts 497、Host 717、JS `pev.*` 21+9 门禁。

## 1. 隔离兼容探针（compat，全量 PASS）

命令：`tools/test_game.ps1 -GameDir <game> -CoreZip <候选> -LegacyDir dist/release-2.0.0 -Output D:\Project\pev-ingame-evidence-20270101`

`test_game.ps1` 退出码 0；模式 `vanilla`, `vanilla-return`, `core`, `return`, `save`, `world`, `create`, `absent`, `restore` 的行尾均为 `DONE`。报告和截图在 `compat/`。这验证了旧 2.0 包/旧谱在这套当前 Core+Host 上的加载、保存、缺包保留和恢复兼容性路径；其中 `save` 的记录包含 WP Writes 失败时保留旧文件、`absent`/`restore` 包含缺提供者与恢复。

## 2. NoiseField 当前遮罩场景（noise-mask）

在同一个一次性游戏副本里安装候选 `PEV.Core-3.0.0.zip` 与当前 `NoiseField.event`，使用 `tests/PEV.NoiseProbe` 在隔离谱面中生成圆形 SpriteMask，然后通过 `Camera.Render()` 取 960×540 RGB 截图：

- `star-mask-inside.png` / `.txt`：`VisibleInsideMask`，`maskingTarget=mask_circle`；报告 `DONE`，`nf_decorationImage=`、`nf_decorationTag=<i>(无标签)</i>`、`nf_gameObject=`。
- `star-mask-outside.png` / `.txt`：`VisibleOutsideMask`；报告 `DONE`。
- `noise-mask/level.adofai` 是探针现场生成的测试谱面。
- 首次尝试因把单 DLL 内容 SHA 当成了 `AssemblySha256`（实际算法为“路径+内容”组合哈希）而 `NoiseField registered` 失败；纠正隔离副本的 `trusted-modules.json` 后两个场景均完成。失败的尝试不计入证据。
- 探针在 `DONE` 后没有在 55 秒内退出，运行器杀掉进程；截图和报告已写完毕且存在。该退出延迟不是渲染失败。

## 3. 7 包同时在场的加载验收（all-loaded）

在同一个隔离副本 `scenario/` 放入候选的**全部 7 个 `.event`**，为 4 个 native 包预置对应的
`AssemblySha256` 信任，再运行 NoiseProbe 的 `all-loaded` 模式。报告
`noise-mask/all-loaded.txt` 逐项 `PASS registered`：`pev.black-hole`, `pev.camera-warp`,
`pev.color-grading`, `pev.noise-field`, `pev.noise-field-state`, `pev.pulse`,
`pev.screen-shake`, `pev.video`（7 包共 8 个官方事件），并在同一编辑器里完成
`NoiseField row added` / `params updated` 和截图 `all-loaded.png`，结尾 `DONE`。

这只证明“当前 7 包能同时被真实编辑器加载并注册”，**不等于**逐一完成了编辑/保存/导出/重开全链路。

## 4. 当前 7 包/8 事件的保存→重开→导出（all-roundtrip）

同一隔离编辑器中把 8 个官方事件全部通过 `editor.AddEventAtSelected` 插入一个新谱面，依次执行
`SaveState` → `SaveLevel` → `OpenLevel` 重开 → 检查 `LevelStorage.TryGetData` → `GetExportLevelFiles`：

- 报告 `noise-mask/all-roundtrip.txt`：8 个 `added ...`，`saved_len=7967`，`PASS chart saved`；
- 8 个事件全部 `PASS roundtrip reloaded ...`；
- `PASS roundtrip export produced files`，导出列表含 `main.adofai` 与全部 7 个 `.event`；
- 保存谱面 `noise-mask/level.adofai`；导出谱面 `noise-mask/main.adofai`（因 `.gitignore` 的 `*.adofai` 规则被强制加入证据）。

这覆盖了当前 7 包的**同时加载、插入、保存、重开、事件存活和导出文件集合**；仍未覆盖每一事件的运行时视觉差异、addParticle/AddText/AddObject 自定义面板，以及 text/multi-tag/cutoff 图形断言。

## 5. 四类原生对象的真实编辑器 metadata 检查（native-families）

用 `tests/PEV.NoiseProbe/NativeFamilyFixture` 构造了一个测试包，三个 decoration 事件分别声明
`nativeType: AddText` / `AddParticle` / `AddObject`，都带自定义参数 `probeParam`。在隔离编辑器中
真实加载该包后，读取 `GCS.levelEventsInfo` 并确认三家的 `propertiesInfo` 都含由
`DecorationParams.PanelKey` 计算出的自定义 key：

- `AddText key=__pev_1514405830_probeParam present=true`
- `AddParticle key=__pev_1626778519_probeParam present=true`
- `AddObject key=__pev_1110158738_probeParam present=true`
- 报告：`noise-mask/native-families.txt`（`DONE`）。

这补齐了真实编辑器里三家 **LevelEventInfo 注入**的证据；仍未做真实 Inspector 的截图/点击操作。

## 未覆盖 / 不能据此宣称

- **没有**逐个官方事件的显示效果/运行时视觉核对（只做了当前 7 包的同谱 8 事件往返）。
- **没有** AddText/AddParticle/AddObject 三家的真实 Inspector 点击/截图；只验证了自定义参数 key 已注入真实编辑器元数据。
- NoiseProbe 只跑了星形 + 圆形 mask 的 inside/outside；没有重跑 text mask、多实例 per-target-tag、多 mask cutoff 图形对照或位移/glow 外漏的像素断言。
- 这些剩余项仍属于 `docs/KNOWN-ISSUES.md` 的发布阻断项；本证据关闭兼容路径、7 包 8 事件往返、四类 metadata 注入与两个遮罩场景，未关闭全部像素断言。
