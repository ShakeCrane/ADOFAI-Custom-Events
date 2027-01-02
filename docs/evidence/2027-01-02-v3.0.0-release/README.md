# PEV v3.0.0 LTS — 2027-01-02 发布证据

本目录是 **PEV v3.0.0 LTS 正式发布（2027-01-02 NoiseField 触点以实际可见噪域为准修复后覆盖封存版）**的封存证据。产物由干净提交
`b0888ec02d57f88f87d1571a037dd19b2eed37a3`（C1，冻结所有打包输入）构建；随后只追加本目录证据，唯一正式 tag `v3.0.0` 指向包含本目录的最终提交（该提交相对 C1 不修改任何打包输入）。C1 构建日志见 [candidate-build.txt](./candidate-build.txt)；干净 clone 重新恢复依赖并构建的 10/10 逐字节比对见 [c2-rebuild.log](./c2-rebuild.log) 与 [c2-rebuild-compare.txt](./c2-rebuild-compare.txt)。

## 1. 发布构件（9 个 + SHA256SUMS.txt）

全部字节与 `PEV.Core-3.0.0.zip` / `PEV.Studio-3.0.0.zip` / 7 个 `.event` 的 SHA-256 见 [release-SHA256SUMS.txt](./release-SHA256SUMS.txt)（该文件本身 SHA-256：`3DBF41DDCBC6C5D188014CE913995EA6999A65E09C8018536222F1FD7F5B6B09`）。

| 构件 | SHA-256 |
|---|---|
| `PEV.Core-3.0.0.zip` | `A5A60630B6DEA73CECB68FD838097C73F2BBEC39CC81E8CD65DDD21FBEA6BBE2` |
| `PEV.Studio-3.0.0.zip` | `7ABFB824B197F73539A7030CF8721933211C2CCB5E336AF43F218A7C0B64EA44` |
| `BlackHole.event` | `339CD18751E4773A4CD07B09DA375E1E1131023096098B759474E7794DE8FC1C` |
| `CameraWarp.event` | `FF7869B8F8DBA8D8DC4241047F534ABD7114C764C31FAC41FBA703F56B16FD73` |
| `ColorGrading.event` | `4E949E1FA7C95006E6AC1451F56E1879376E74BF2EAB19ED2C25C47AAC94FD13` |
| `NoiseField.event` | `033117C0AEE6B17209AE3DB5B1F4CE85C0BF45DB2B1C031CE4054768026CD104` |
| `Pulse.event` | `223EBB3873CB7DC0CF9ED664FDBB720CA7363D20009B02FAC45A3BE6BF4F47FE` |
| `ScreenShake.event` | `D269EEB3EB0EBAB2004CE6A2094C88173E40A46DBC21A02EDCEB3E678E3C3B6A` |
| `Video.event` | `85B25AB1AF255E529D2C96FB030F1572FE7D716442902E9AFBAD655977A1C076` |

关键绑定：

- `PEV.Core.dll` `6011E5EC6268C5BF0D6CD5F5F0D265841F4F78F7A396391755362696F48180C0`
- `PEV.Contracts.dll` `D5C264A8BF62696A02931BBA5EC028A4FB225F7F06F70BFB149E641415E7F72A`
- `PEV.Host.ADOFAI.dll` `4937BB94CB38CCD6678C7A6C4A7D7905989217A1FD409C8A3BCE266142ABF5E9`
- `PEV.Core-3.0.0.zip`：11 项，单一 `PEV.Core/` 根；含 Core、Contracts、Jint、Acornima、Host 与三份第三方 notices/LICENSE。
- `PEV.Studio-3.0.0.zip`：**137 项**，单一 `PEV.Studio/` 根；无任何 `host-enums.json`、无内嵌枚举目录数据；含 7 模板、AI 规范、9 个 skill 文件、零游戏数据 `tools/HostEnumCatalog/` 生成器源码（`HostEnumCatalog.csproj` 含 `RollForward=Major` + `Program.cs`）、109 个 notices 与 LICENSE。独立解压至仓库外临时目录后执行 `dotnet run --project PEV.Studio/tools/HostEnumCatalog/HostEnumCatalog.csproj` 成功生成 `enums=3419 members=32953`。产物构建时的负向断言检查了 `host-enums.json`、`PEV_HOST_ENUMS_TEXT`、枚举标记和 bundle 引用。
- 所有产物由 `tools/build_release.py --game-dir <real r152 game> --out <sealed-release-dir>` 构建，日志含 `RELEASE DIR READY`，无 `SOURCE SYNC`/`DIRTY/CANDIDATE`。
- 本次仅 `NoiseField.event` 与包含更新文档/模板的 `PEV.Studio-3.0.0.zip` 改变字节；`PEV.Core-3.0.0.zip` 与其余 6 个事件包保持上一轮哈希。`NoiseField.event` 的包内 runtime DLL 集合指纹为 `906A129ECA36946582D584F3E6D4605FEF315B755E322D3F95F5C89AE041375A`，内容指纹为 `355C7C82FB6AE2336B5FB5323F1BD524511396E14BBFFD8623F01A5F2CCB65B5`；manifest 已追加旧 v3.0.0 内容/程序集指纹（`3ED992FD…`/`0ED0E0F0…`、`9EC51B…`/`9FF219DE…`），旧锁可继续选中新 provider。

## 2. 构建与验证环境

- OS：Windows x64（实测）。
- 游戏：*A Dance of Fire and Ice* Steam r152（`Assembly-CSharp` build `3e8c565`, 2026-12-20）；Unity `6000.3.25f1`；UMM `0.33.0.0`。
- 真实游戏文件只读指纹：`Assembly-CSharp.dll` SHA-256 `5D0C94F05E757844FA6EF43E0BF8912F393160AC7EB123C5A36CC929D9D8E68D`；`globalgamemanagers` SHA-256 `4CCF077B4335CD85A8446D7410078605D16EF65D895DAB429A70287A55223539`。
- 所有实机测试只在 GUID 命名的一次性临时游戏副本中执行；真实游戏 `Mods/` 与谱面未被修改。
- 可复验来源是外部封存目录（`<sealed-release-dir>`）与干净 clone C2 输出的 10/10 逐字节比对；GitHub Release 上传只取封存件。`dist/release-3.0.0` 已同步为封存件以支撑 `test_official_events.py` 台账核验。

## 3. 无头门禁（最终冻结代码复验）

- Core：**131 / 131**（`HEADLESS SUMMARY pass=131 fail=0 total=131`；含 117 项原回归 + 14 项 `Budget_*` 回归，新增编辑态试放预览释放、单槽位 `compileOnly` 余量与 `ReservedBytes` 精确记账、`VideoMediaConverter` UNC/盘符相对路径拒绝及 `Dispose` 排队取消；事件模块已先 Release 构建）。原始输出见 [headless/core-tests.log](./headless/core-tests.log)。
- Python：**23 / 23**（`tools/test_v2_suite.py`，[headless/python-suite.log](./headless/python-suite.log)，新增 Host ABI 命名空间纯度与逃生口拆分回归）。
- NoiseField mask/触点可见性合约：**10 / 10**（[headless/mask-contract.log](./headless/mask-contract.log)；源码正则 + 手写 CPU 模型，**不执行 HLSL**，仅作静态合约补充；新增断言要求 `UpdateContacts` 在最终导出之后、`BuildTouch` 之前运行，隐藏候选不得写 `TouchPosArray` 或刷新 `ContactSlot`）。
- Studio：`npm run check` 通过；无游戏目录 **75 pass / 2 skip**，带 `ADOFAI_GAME_DIR` **77 pass / 0 skip**（[headless/studio-no-game.log](./headless/studio-no-game.log)、[headless/studio-with-game.log](./headless/studio-with-game.log)）；`npm run docs` 后生成物无漂移。
- Contracts ABI：v2 **497** / v3 **621**；Host ABI **683** Contract-1 项（含摘要；按 §2.1 排除 34 项 `[Assembly-CSharp]` 逃生口，`PEV.Editor`/`PEV.Registry` 内部类不再导出）；JS `pev.*` **21 signatures + 9 callbacks**；Core boundary debt 未增加（`33/12/7/5/1/19`，实现规模指标，不是规范冻结对象）。见 [headless/abi-gates.log](./headless/abi-gates.log)。
- 规范冻结门禁：`check_official_events.py --verify-legacy-sources` **7 packages / additive=0 / 30 资产重算通过**（legacy 台账共 37 条真实资产；本机未设 `%TEMP%\pev-rc1-assets`，rc.1 的 7 个包跳过）；`check_manifest_contract.py` **187 frozen vectors / 7 official manifests / source parity**（构建器未配置本地枚举目录时跳过 5 个 Enum 成员样例；[headless/spec-gates-enum-local.log](./headless/spec-gates-enum-local.log) 使用仓库外本地临时目录执行全部 187 项）；`check_storage_contract.py` **76 golden vectors**；`test_official_events.py` **26 / 26**（[headless/official-events-tests.log](./headless/official-events-tests.log)）；`test_manifest_storage.py` **13 / 13**（[headless/manifest-storage-tests.log](./headless/manifest-storage-tests.log)）；MCP 公共面 **15 tools / 2 prompts / 6 resources / additive=0**。见 [headless/spec-gates.log](./headless/spec-gates.log)。
- 本机真实枚举目录（由 r152 Managed DLL 生成，位于仓库外）仅用于本地校验/打包显式输入，未进入本目录、仓库当前树或任何发布 ZIP。仓库当前树与发布 ZIP 中均无 `host-enums.json` 目录文件或嵌入枚举数据（仅有校验代码的格式标记与历史说明文本）。

## 4. 隔离实机：旧兼容 9 模式（`compat/`）

用最终封存 `PEV.Core-3.0.0.zip` 与 `dist/release-2.0.0` 旧包运行 `tools/test_game.ps1`（实际命令退出码 0）：9 个模式 `vanilla`、`core`、`create`、`save`、`absent`、`restore`、`return`、`world`、`vanilla-return` 全部完成，报告末行 `DONE`，无 FAIL/致命/非预期异常；负向用例日志包含预期注入的 IOException（替换失败）、文件共享冲突与缺资产导出失败。报告、原始 `.log`、保存谱/PNG/adozip 均在 `compat/`；`compat` 报告文件不含进程退出码，退出码 0 来自运行命令本身。

`compat/before.sha256` / `after.sha256` 记录候选与旧包/旧谱对照；该组证明旧 2.0 兼容、`PEV.Proof` 对象、注释撤销、保存、world/sublevel 导出与恢复、缺包只读保留等。它不加载当前 7 个官方包——当前官方包由第 5 节覆盖。

## 5. 隔离实机：官方七包 / 原生对象 / 遮罩 / 迁移 / 信任（`noise/`）

用最终封存 `PEV.Core-3.0.0.zip` + 最终 7 个 `.event` 运行 `tools/test_noise_probe.ps1`（新一次性副本，默认 19 模式）。**19/19 PASS**，`run-summary.txt` 中每模式 `terminal=DONE`、`shaderBundleWarnings=0 otherWarnings=0`、`benignHostNoise=2`（`Discord was not initialized` 与隔离副本无 Steam 客户端时的 `Failed to initialize steamworks: ... NoSteamClient` 启动噪声）；`legacy-*` 各允许并实际出现 1 次预期的备份失败测试异常。隔离运行器在观察到 `DONE` 后终止自有临时副本进程（`run-summary.txt` 记为 `exit=-1 killedAfterDone=True`，不是进程自然退出码）。原始报告、`.log`、PNG、导出 ZIP/谱面均在 `noise/`。

关键结果：

- **`all-loaded` / `all-roundtrip`**：7 包/8 官方事件注册、加载；8 个事件全部以非默认参数插入→保存→重开→导出 ZIP并解包逐值断言。参数覆盖如 BlackHole `distortion=1.65`、CameraWarp `strength=1.35,ease=InOutQuad,color=80c0ff`、ColorGrading `exposure=0.75,contrast=0.25`、NoiseField `shape=Circle,coastWidth=0.8,animationSpeed=0.25`、NoiseFieldState `action=WarnThenActive,warningDuration=1.35`、Pulse `duration=5.5,color=ff8800`、ScreenShake `strength=2.25`、Video `speed=1.75,start=1.5,loop=true,muted=false`。导出包含 7 个官方 `.event` 与 `main.adofai`。
- **`native-e2e`**：使用合成探针包 `test.native-families`（含 text/particle/object 三个事件，不是官方 7 包）——AddText / AddParticle / AddObject 三类原生对象通过真实 `editor.AddEventAtSelected` 落行；逐家族断言：`row.eventType` 精确为原生家族、`row.IsDecoration`、真实运行时类型 `scrTextDecoration` / `scrParticleDecoration` / `scrObjectDecoration` active、原生字段类型（AddParticle `color` 为 `MinMaxGradient`/`SerializedMinMaxGradient`；AddText `decText` String、`font:FontName`、`color:Color`；AddObject `objectType:ObjectDecorationType` 默认 Floor 等），按真实 r152 元数据确认各家族字段存在性（AddText 无 `decorationImage/maskingTarget`、AddParticle 无 `maskingTarget`、AddObject 无 `decorationImage/maskingType/maskingTarget`）；4 个自定义参数（Float/LongString/Enum:Ease/Color）面板 key 存在并有默认值；设非默认值→Undo 恢复默认→Redo 恢复编辑→`RemoveEvent`+Undo 恢复 UID/参数/活动装饰；保存→重开→导出解包逐值、UID、版本、参数断言（三行真实原生载体，导出包含 `NativeFamilyFixture.event` + `main.adofai`），`NATIVE_E2E_DONE`。
- **`trust-revoke`**：4 个原生包预置信任后加载；撤销 `pev.noise-field` 后重载，`activeNative=3 pending=1 targetRegistered=false targetRows=2 placeholders`；调用与生产提示相同的内部 `ApprovePermanently(PendingRequest)` 再 reload 后 `activeNative=4 pending=0 allEventsRegistered=true uidPreserved=true`，`trusted-modules.json` 含目标指纹。**如实边界**：已加载程序集在撤销后不能被 .NET Framework 卸载，撤销在下次加载/重启后完全生效，不是即时停用正在运行的代码。
- **`legacy-v20` / `legacy-v21`**：明确的**产物派生旧格式夹具**（`SYNTHETIC ... NOT saved by the old runtime`，由真实 `dist/release-2.0.0`/`2.1.0` 包指纹与旧 `pev2:`/`@PEV2` 载体格式构造，不是旧 Core 实际保存的文件）。两版均：8 事件非默认参数与 UID/用户 tag 恢复；虚拟 `decorationImage`/`maskingTarget` 旧标记清除；`SaveLevel` 生成 `.pev3-migration.bak` 且字节等于原谱；占用备份路径模拟失败时旧谱字节不变且临时文件清理；SaveAs 旧源文件字节保持、目标迁移并重开；`legacy_restored_* = 8/8`。参见 `noise/legacy-v20.txt`、`legacy-v21.txt`。
- **真实旧包结构兼容探针（`legacy-packages/`）**：用真实 `dist/release-2.0.0` 与 `dist/release-2.1.0` 的 7 个旧 `.event` 包分别运行 `legacy-packages` 模式。两份报告均达到 `LEGACY_PACKAGES_DONE` / `DONE`：8 个事件注册、经真实编辑器 API 插入、保存、重开后 8/8、导出 7 包+`main.adofai` 全部 PASS。**同时如实披露**：隔离运行器因历史 native 模块（ColorGrading/NoiseField/BlackHole）对自带旧 r150 时代 bundle 在 r152 打印 missing-shader WARN 而返回非零；即真实旧包的结构性 load/insert/save/reopen/export 通过，但**旧 native bundle 自身在 r152 的完整视觉效果未验证**。旧锁图表在当前 LTS 中选择的是当前 3.0.0 provider 包（其渲染与 mask 像素已由 `noise/` 验证）。详见 `legacy-packages/README.txt`、`v20.txt`、`v21.txt`。
- **NoiseField 遮罩像素断言**：同一帧关闭/开启 `PEV.NF.Layer.*`，禁用 HUD Canvas 后对比；两次 OFF 基线为稳定参考。`ApplyNativeMask` 在 `WarpActive`/`DilateRing` **之前**裁剪，因此海岸线、红边（`effect.y`）和 5-pass 外发光（`effect.z`）沿遮罩边缘重新计算，不再被后置 `ApplyNativeMaskFinal` 硬切。断言同时检查重算边缘/外发光带内存在可见变化（`edge_band_changed > 0`），且超出理论外扩半径 `expandPx`（由 `coastWidth`/`outlineWidth`/计算分辨率与 4 px AA 带推导）的远端区域变化严格为 **0**（`far_changed == 0`）。6 个场景全部通过：

| 模式 | 内部变化 | 外部变化 | 重算边缘/外发光带 | 远端泄漏 | 备注 |
|---|---:|---:|---:|---:|---|
| `star-mask-inside` | 510 | 2600 | **2600** | **0** | 默认参数，`expandPx=63.423`，`far_total=492568` |
| `star-mask-inside-invert` | 659 | 2577 | **2577** | **0** | 星形目标 + invert，`expandPx=63.423` |
| `star-mask-outside` | 476 | 18320 | **476** | **0** | 圆孔 `scale=200` / `coast=0.08` / `outline=0.01`，`far_total=592` |
| `text-mask-inside` | 1696 | 1015 | **1015** | **0** | 默认参数，`expandPx=63.423`，`threshold_gt=8` |
| `text-mask-inside-invert` | 1696 | 693 | **693** | **0** | 文本目标 + invert，`expandPx=63.423` |
| `text-mask-outside` | 72 | 6263 | **72** | **0** | 圆孔 `scale=200` / `coast=0.08` / `outline=0.01`，`far_total=592` |

  （`DisableV15Features=True`，实机走 legacy SpriteMask provider 路径；报告中的 `pixel_provider` 记录 `compute=NoiseFieldCoverage`、10 个 `Hidden/PEV/PEVNoise_*` shader 变体，无缺失 shader。`*-alpha.png` 是 CPU 目标形状缓存，仅作 alpha 抓取证据，不代表合成结果；文本目标的变化验证的是圆形遮罩裁剪，不是字形 alpha 轮廓遮罩。）
- **`native-families`**：三合成事件 probe key 注入真实 `GCS.levelEventsInfo` 家族表（附带旧元数据检查）；产品行为由 `native-e2e` 真实落行覆盖。
- **正常/反转/无遮罩对照**：`star-normal-flat`、`star-invert-flat`、`text-normal-flat` 全部 PASS，证明渲染层/参数改动生效且非空图。
- **触点以实际可见噪域为准（新增 3 模式）**：真实圆形 SpriteMask（`radiusPx=27.213`）+ 全屏 Rect 噪域，在预览帧最终导出之后向真实 `NoiseField.UpdateContacts` 注入 `PlanetSnapshot`；中心距圆心 `0px`，角落距圆心 `42.957px`（遮罩外且留 4px 余量）。`rect-contact-inside`（`VisibleInsideMask`）：两点同时提交时仅中心可见，`contactCount=1 / hover=True / slots=1`；第二帧淡入产生 `gpuTouches=1`；仅提交被遮角落时两帧均 `contactCount=0 / hover=False / slots=0 / gpuTouches=0`。`rect-contact-outside`（`VisibleOutsideMask`）：仅遮罩外角落可见，`contactCount=1 / gpuTouches=1`；仅提交中心时同样 `0 / False / 0 / 0`。`rect-contact-normal` 无遮罩：中心与角落均可见，`contactCount=2 / slots=2 / gpuTouches=2`。原始逐行 PASS 见 `noise/rect-contact-{inside,outside,normal}.txt`。**边界**：断言检查真实驱动状态/`GpuTouches`/`hoverVisible`，未做人工鼠标录屏；实机只覆盖 r152 legacy SpriteMask，`Ready`/`Disabled` 主体通道与 SpriteAlphaMask 由契约/模型测试固定；同步 1×1 回读在大量重叠层同时命中时的长期帧时间未压测。

## 6. 真实 Inspector / UGUI 截图（`ui/`）

在最终封存产物上用 `-VisibleWindow` 重跑 `native-e2e`（同一合成探针包 `test.native-families`；一次真实可见游戏窗口，非隐藏窗口），三家族均 `selected=True inspectorOpen=True panelActive=True controlsActive=4`，并由游戏 `ScreenCapture` 捕获 960×540 非黑 UI 图：

- `native-e2e-text-ui.png`：非黑像素 **198521**，真实「添加文本」Inspector 面板与选中文本原生对象。
- `native-e2e-particle-ui.png`：非黑像素 **198623**，真实「粒子发射器」Inspector 面板与原生粒子对象。
- `native-e2e-object-ui.png`：非黑像素 **199581**，真实对象 Inspector 与原生对象。
- 另有 `native-e2e.png`（相机视图）、`native-e2e.txt`、`native-e2e.log`、`run-summary.txt`。

说明：截图是游戏真实 UGUI Inspector 渲染而非合成/离屏相机图；选中与打开面板由产品使用的真实编辑器 API（`SelectDecoration`/`ShowInspector`）触发，不是人工鼠标点击录像。`noise/native-e2e.txt` 是默认隐藏窗口运行，`ui/native-e2e.txt` 是相同封存产物的可见窗口运行，两者状态断言一致；隐藏窗口的 `nonblack=0` 仅表示无法截图，见 `ui_screenshot_note`。

## 7. 资源上限与安全边界（实现 + 策略回归）

- 进程级脚本聚合预算：256 MiB 预留/最多 8 并发引擎（编辑态进入试放时同步释放预览沙盒以免双倍计数，且允许最多 1 个同步临时 `compileOnly` 余量槽位，按每账户实际 `ReservedBytes` 记账）；2000 ms 线程 CPU / 5000 ms 滚动窗口按公平份额隔离超限调用方；Core 131 项中包含 14 项 `Budget_*` 回归（正常多引擎不误杀、超内存隔离、超 CPU 隔离、预览→试放切换、单槽位编译余量与 `ReservedBytes`、LUT/层/FFmpeg/缓存/RT/NoiseField 层预算、UNC/盘符相对路径拒绝与 `Dispose` 排队取消）。真实 FFmpeg remux 成功路径在 PATH 有 ffmpeg 时执行通过。
- ColorGrading：16 MiB LUT 读入上限、8 条/12 MiB LRU 缓存、每模块 8 活跃层；Video：全局 FFmpeg 并发 2、队列 16、等待 60 s、缓存 64 条/256 MiB、单 RT ≤ 8,294,400 像素、全局 8 RT/128 MiB、每会话 16 表面、仅可信 PATH 绝对路径 ffmpeg；NoiseField：全局 12 层/256 MiB 估算 RT。
- **证据边界**：Unity 端 RT/资源实际分配与淘汰在无头策略测试中只验证常量/记账/决策，未做长时间 GPU VRAM 压测；估算字节不是 OS 硬配额。TrustGate 的 TOFU、撤销需重启、资源预算、`Native`/Unity 版本绑定等已在 [KNOWN-ISSUES](../../KNOWN-ISSUES.md) 与 [SECURITY](../../../SECURITY.md) 披露。
- Studio/MCP 不提供 `simulate_script`，无 Node vm 脚本执行工具/环境变量逃生口；`workspace.ts` 仅使用 `new Script` 做语法解析，从不调用 `runIn*` 执行包 JS。MCP 15 工具/2 prompts/6 resources 基线通过。

## 8. 已知未覆盖 / 诚实边界

- 三个官方包 `BlackHole`（`blendMode/maskingType/maskingTarget`）、`Video`（`maskingType/maskingTarget/syncFloorDepth`）、`NoiseField`（`blendMode`）的 `hideNative` 是明确规范边界：自定义渲染器未实现这些原生语义；未声称所有原生字段已归还。普通载体不再被宿主强制隐藏 `decorationImage/maskingTarget`，`native-e2e` 与 `star-mask-*` 已验证相关字段/可见性状态。官方七个事件包当前不含 AddParticle/AddText/AddObject 类型事件；这三类原生对象的真实能力由合成 `test.native-families` 探针验证。
- 旧 2.0/2.1 迁移用真实旧包指纹派生的旧格式夹具（非旧 Core 实际保存谱）；最终证据没有由旧 Core 运行时实际保存后再升级的旧谱文件记录。`rc.1` 是历史预发布、不支持，不在白名单（legacy 台账标记为不可 `legacyEligible`，门禁拒绝将其指纹加入 manifest），旧 rc.1 谱含官方事件行需删除重加或显式迁移。
- 真实 2.0/2.1 旧包的结构性兼容（注册/插入/保存/重开/导出）已通过；旧包内嵌的 r150 时代 native bundle 在 r152 会对其自身 shader 打印缺失 WARN，旧 native 二进制自身的完整视觉渲染不在已验证范围内。旧锁图表由当前 provider 包承接渲染。
- 无人工 OS 鼠标点击录像；有真实可见窗口 Inspector 状态断言与非黑截图；`native-e2e` 及 UI 截图基于合成探针夹具，官方七包由 `all-loaded/all-roundtrip/trust-revoke/mask` 覆盖。
- 无代码签名证书/SLSA 声明；发布以 SHA-256 校验和与 GitHub 资产摘要为准；没有 SBOM/签名附件。
- 真实游戏仅在 Windows x64 r152/UMM 0.33.0.0 验证；其他平台/版本未承诺。未来 ADOFAI/Unity 更新只围绕 Contract 1 做两端适配。

## 9. 复验入口

- `tools/test_game.ps1 -GameDir <real game> -CoreZip <PEV.Core-3.0.0.zip> -LegacyDir dist/release-2.0.0 -Output <new dir>`
- `tools/test_noise_probe.ps1 -GameDir <real game> -CoreZip <PEV.Core-3.0.0.zip> -EventDir <dir with 7 .event> -Output <new dir>`（可加 `-Modes native-e2e -VisibleWindow` 复现 UI 截图；本机真实枚举目录由脚本自动在输出目录生成、只作为本地打包输入，不随发布物分发）
- 校验和：对 `release-SHA256SUMS.txt` 每行 `<SHA256> *<file>` 用 `Get-FileHash`/`sha256sum` 对照 9 个封存构件。
