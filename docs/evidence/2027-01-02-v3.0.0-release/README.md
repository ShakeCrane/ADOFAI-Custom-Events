# PEV v3.0.0 LTS — 2027-01-02 发布证据

本目录是 **PEV v3.0.0 LTS 正式发布**的封存证据。产物由干净提交
`9938dcf1f20051df2b2a0d231572c74b91c9c315`（C1，冻结所有打包输入）构建；随后只追加本目录与非打包发布文档（C2），并由 C2 干净重建逐字节复验一致（见 [candidate-build.txt](./candidate-build.txt) 与仓库 Release 说明）。唯一正式 tag `v3.0.0` 指向 C2。

## 1. 发布构件（9 个 + SHA256SUMS.txt）

全部字节与 `PEV.Core-3.0.0.zip` / `PEV.Studio-3.0.0.zip` / 7 个 `.event` 的 SHA-256 见 [release-SHA256SUMS.txt](./release-SHA256SUMS.txt)（该文件本身 SHA-256：`4BF4E60C32452A3847B4911C1CBB8D37E17B864FAD5FF7B7B36B640F1742F221`）。

| 构件 | SHA-256 |
|---|---|
| `PEV.Core-3.0.0.zip` | `3E7576E7364D42C4431681A329CAA0D02F12B96E9F4F4F3907C8A83B38332F19` |
| `PEV.Studio-3.0.0.zip` | `35B33C434E8C9645475D8DC2F0CACAB389E6BDEF90E63086EDF6A19B51B6842B` |
| `BlackHole.event` | `339CD18751E4773A4CD07B09DA375E1E1131023096098B759474E7794DE8FC1C` |
| `CameraWarp.event` | `FF7869B8F8DBA8D8DC4241047F534ABD7114C764C31FAC41FBA703F56B16FD73` |
| `ColorGrading.event` | `4E949E1FA7C95006E6AC1451F56E1879376E74BF2EAB19ED2C25C47AAC94FD13` |
| `NoiseField.event` | `AD0958579C571B4A21E28E671E6C1CE783DAD0A0433B02D0EB84C984FF90B724` |
| `Pulse.event` | `223EBB3873CB7DC0CF9ED664FDBB720CA7363D20009B02FAC45A3BE6BF4F47FE` |
| `ScreenShake.event` | `D269EEB3EB0EBAB2004CE6A2094C88173E40A46DBC21A02EDCEB3E678E3C3B6A` |
| `Video.event` | `C29D0C88A4A36DBA0669EDB5DF8D1FD57F434787D94E1C63E01870C30503701A` |

关键绑定：

- `PEV.Core.dll` `EB60FEACC4E73FD16673B480F388691BF4CA2303C6B103DA803E26060763C633`
- `PEV.Contracts.dll` `D5C264A8BF62696A02931BBA5EC028A4FB225F7F06F70BFB149E641415E7F72A`
- `PEV.Host.ADOFAI.dll` `32C611843ECB0A6B79197D9466BCBF355488A831CE3EEB17C9C0E76D9C40441A`
- `PEV.Core-3.0.0.zip`：11 项，单一 `PEV.Core/` 根；含 Core、Contracts、Jint、Acornima、Host 与三份第三方 notices/LICENSE。
- `PEV.Studio-3.0.0.zip`：**135 项**，单一 `PEV.Studio/` 根；无任何 `host-enums.json`、无内嵌枚举目录数据；含 7 模板、AI 规范、9 个 skill 文件、109 个 notices 与 LICENSE。产物构建时的负向断言检查了 `host-enums.json`、`PEV_HOST_ENUMS_TEXT`、枚举标记和 bundle 引用。
- 所有产物由 `tools/build_release.py --game-dir <real r152 game> --out D:\Project\pev-release-20270102-C1` 构建，日志含 `RELEASE DIR READY`，无 `SOURCE SYNC`/`DIRTY/CANDIDATE`。

## 2. 构建与验证环境

- OS：Windows x64（实测）。
- 游戏：*A Dance of Fire and Ice* Steam r152（`Assembly-CSharp` build `3e8c565`, 2026-12-20）；Unity `6000.3.25f1`；UMM `0.33.0.0`。
- 真实游戏文件只读指纹：`Assembly-CSharp.dll` SHA-256 `5D0C94F05E757844FA6EF43E0BF8912F393160AC7EB123C5A36CC929D9D8E68D`；`globalgamemanagers` SHA-256 `4CCF077B4335CD85A8446D7410078605D16EF65D895DAB429A70287A55223539`。
- 所有实机测试只在 GUID 命名的一次性临时游戏副本中执行；真实游戏 `Mods/` 与谱面未被修改。
- 干净树构建、重建产物与 `dist/release-3.0.0` 的逐字节一致性由发布流水线复验；本目录证据全部来自上述封存哈希。

## 3. 无头门禁（C1 及 C2 复验）

- Core：**128 / 128**（`HEADLESS SUMMARY pass=128 fail=0 total=128`；含 117 项原回归 + 11 项新增 `Budget_*` 聚合预算/资源上限策略回归；事件模块已先 Release 构建）。
- Python：**22 / 22**（`tools/test_v2_suite.py`）。
- NoiseField mask 合约：**8 / 8**（源码正则 + 手写 CPU 模型，**不执行 HLSL**，仅作静态合约补充）。
- Studio：`npm run check` 通过；无游戏目录 **75 pass / 2 skip**，带 `ADOFAI_GAME_DIR` **77 pass / 0 skip**；`npm run docs` 后生成物无漂移。
- Contracts ABI：v2 **497** / v3 **621**；Host ABI **762**（含摘要）；JS `pev.*` **21 signatures + 9 callbacks**；Core boundary debt 未增加（`33/12/7/5/1/19`，实现规模指标，不是规范冻结对象）。
- 规范冻结门禁：`check_official_events.py` **7 packages / additive=0 / legacy 台账校验通过**；`check_manifest_contract.py` **187 frozen vectors / 7 official manifests / source parity**（无本地枚举目录时 5 个 Enum 成员样例跳过；本机有目录时全部执行）；`check_storage_contract.py` **76 golden vectors**；`test_official_events.py` **26** 项；`test_manifest_storage.py` **13** 项；MCP 公共面 **15 tools / 2 prompts / 6 resources / additive=0**。
- 本机真实枚举目录（由 r152 Managed DLL 生成，位于仓库外）仅用于本地校验/打包显式输入，未进入本目录、仓库当前树或任何发布 ZIP。

## 4. 隔离实机：旧兼容 9 模式（`compat/`）

用最终封存 `PEV.Core-3.0.0.zip` 与 `dist/release-2.0.0` 旧包运行 `tools/test_game.ps1`（实际命令退出码 0）：9 个模式 `vanilla`、`core`、`create`、`save`、`absent`、`restore`、`return`、`world`、`vanilla-return` 全部完成，报告末行 `DONE`，无 fatal/异常；报告、原始 `.log`、保存谱/PNG/adozip 均在 `compat/`。

`compat/before.sha256` / `after.sha256` 记录候选与旧包/旧谱对照；该组证明旧 2.0 兼容、`PEV.Proof` 对象、注释撤销、保存、world/sublevel 导出与恢复、缺包只读保留等。它不加载当前 7 个官方包——当前官方包由第 5 节覆盖。

## 5. 隔离实机：官方七包 / 原生对象 / 遮罩 / 迁移 / 信任（`noise/`）

用最终封存 `PEV.Core-3.0.0.zip` + 最终 7 个 `.event` 运行 `tools/test_noise_probe.ps1`（新一次性副本，默认 16 模式）。**16/16 PASS**，`run-summary.txt` 中每模式 `terminal=DONE`、`shaderBundleWarnings=0 otherWarnings=0`、`benignHostNoise=1`（`Discord was not initialized` 宿主噪音）；`legacy-*` 各允许并实际出现 1 次预期的备份失败测试异常。原始报告、`.log`、PNG、导出 ZIP/谱面均在 `noise/`。

关键结果：

- **`all-loaded` / `all-roundtrip`**：7 包/8 官方事件注册、加载；8 个事件全部以非默认参数插入→保存→重开→导出 ZIP并解包逐值断言。参数覆盖如 BlackHole `distortion=1.65`、CameraWarp `strength=1.35,ease=InOutQuad,color=80c0ff`、ColorGrading `exposure=0.75,contrast=0.25`、NoiseField `shape=Circle,coastWidth=0.8,animationSpeed=0.25`、NoiseFieldState `action=WarnThenActive,warningDuration=1.35`、Pulse `duration=5.5,color=ff8800`、ScreenShake `strength=2.25`、Video `speed=1.75,start=1.5,loop=true,muted=false`。导出包含 7 个官方 `.event` 与 `main.adofai`。
- **`native-e2e`**：AddText / AddParticle / AddObject 三类原生对象通过真实 `scEditor.AddEventAtSelected` 落行；逐家族断言：`row.eventType` 精确为原生家族、`row.IsDecoration`、真实运行时类型 `scrTextDecoration` / `scrParticleDecoration` / `scrObjectDecoration` active、原生字段类型（AddParticle `color` 为 `MinMaxGradient`/`SerializedMinMaxGradient`；AddText `decText` String、`font:FontName`、`color:Color`；AddObject `objectType:ObjectDecorationType` 默认 Floor 等），按真实 r152 元数据确认各家族字段存在性（AddText 无 `decorationImage/maskingTarget`、AddParticle 无 `maskingTarget`、AddObject 无 `decorationImage/maskingType/maskingTarget`）；4 个自定义参数（Float/LongString/Enum:Ease/Color）面板 key 存在并有默认值；设非默认值→Undo 恢复默认→Redo 恢复编辑→`RemoveEvent`+Undo 恢复 UID/参数/活动装饰；保存→重开→导出解包逐值、UID、版本、参数断言（三行真实原生载体），`NATIVE_E2E_DONE`。
- **`trust-revoke`**：4 个原生包预置信任后加载；撤销 `pev.noise-field` 后重载，`activeNative=3 pending=1 targetRegistered=false targetRows=2 placeholders`；调用与生产提示相同的内部 `ApprovePermanently(PendingRequest)` 再 reload 后 `activeNative=4 pending=0 allEventsRegistered=true uidPreserved=true`，`trusted-modules.json` 含目标指纹。**如实边界**：已加载程序集在撤销后不能被 .NET Framework 卸载，撤销在下次加载/重启后完全生效，不是即时停用正在运行的代码。
- **`legacy-v20` / `legacy-v21`**：明确的**产物派生旧格式夹具**（`SYNTHETIC ... NOT saved by the old runtime`，由真实 `dist/release-2.0.0`/`2.1.0` 包指纹与旧 `pev2:`/`@PEV2` 载体格式构造，不是旧 Core 实际保存的文件）。两版均：8 事件非默认参数与 UID/用户 tag 恢复；虚拟 `decorationImage`/`maskingTarget` 旧标记清除；`SaveLevel` 生成 `.pev3-migration.bak` 且字节等于原谱；占用备份路径模拟失败时旧谱字节不变且临时文件清理；SaveAs 旧源文件字节保持、目标迁移并重开；`legacy_restored_* = 8/8`。参见 `noise/legacy-v20.txt`、`legacy-v21.txt`。
- **NoiseField 遮罩像素断言**：同一帧关闭/开启 `PEV.NF.Layer.*`，禁用 HUD Canvas 后对比；两次 OFF 基线为稳定参考。`outside_changed`/`inside_changed` 为超过通道阈值 8 的稳定变化像素。6 个 mask 场景全部通过：

| 模式 | 内部变化 | 外部变化 | 备注 |
|---|---:|---:|---|
| `star-mask-inside` | 501 | **0** | `inside_total=1696`，`boundary_ignored=1368` |
| `star-mask-inside-invert` | 571 | **0** | 反转 |
| `star-mask-outside` | **0** | 10046 | 圆外可见 |
| `text-mask-inside` | 1696 | **0** | 文本遮罩 |
| `text-mask-inside-invert` | 1695 | **0** | 文本反转 |
| `text-mask-outside` | **0** | 3382 | 文本圆外 |

  （4 px 边界带因解析半径近似/抗锯齿而排除；该带外任何泄漏会硬失败。`DisableV15Features=True`，实机走 legacy SpriteMask provider 路径；报告中的 `pixel_provider` 记录 `compute=NoiseFieldCoverage`、10 个 `Hidden/PEV/PEVNoise_*` shader 变体，无缺失 shader。`*-alpha.png` 是 CPU 目标形状缓存，仅作 alpha 抓取证据，不代表合成结果。）
- **`native-families`**：三合成事件 probe key 注入真实 `GCS.levelEventsInfo` 家族表（附带旧元数据检查）；产品行为由 `native-e2e` 真实落行覆盖。
- **正常/反转/无遮罩对照**：`star-normal-flat`、`star-invert-flat`、`text-normal-flat` 全部 PASS，证明渲染层/参数改动生效且非空图。

## 6. 真实 Inspector / UGUI 截图（`ui/`）

在最终封存产物上用 `-VisibleWindow` 重跑 `native-e2e`（一次真实可见游戏窗口，非隐藏窗口），三家族均 `selected=True inspectorOpen=True panelActive=True controlsActive=4`，并由游戏 `ScreenCapture` 捕获 960×540 非黑 UI 图：

- `native-e2e-text-ui.png`：非黑像素 **198334**，真实「添加文本」Inspector 面板与选中文本原生对象。
- `native-e2e-particle-ui.png`：非黑像素 **198706**，真实「粒子发射器」Inspector 面板与原生粒子对象。
- `native-e2e-object-ui.png`：非黑像素 **199489**，真实对象 Inspector 与原生对象。
- 另有 `native-e2e.png`（相机视图）、`native-e2e.txt`、`native-e2e.log`、`run-summary.txt`。

说明：截图是游戏真实 UGUI Inspector 渲染而非合成/离屏相机图；选中与打开面板由产品使用的真实编辑器 API（`SelectDecoration`/`ShowInspector`）触发，不是人工鼠标点击录像。`noise/native-e2e.txt` 是默认隐藏窗口运行，`ui/native-e2e.txt` 是相同封存产物的可见窗口运行，两者状态断言一致；隐藏窗口的 `nonblack=0` 仅表示无法截图，见 `ui_screenshot_note`。

## 7. 资源上限与安全边界（实现 + 策略回归）

- 进程级脚本聚合预算：256 MiB 预留/最多 8 并发引擎；2000 ms 线程 CPU / 5000 ms 滚动窗口按公平份额隔离超限调用方；Core 128 项中包含 11 项 `Budget_*` 回归（正常多引擎不误杀、超内存隔离、超 CPU 隔离、LUT/层/FFmpeg/缓存/RT/NoiseField 层预算）。真实 FFmpeg remux 成功路径在 PATH 有 ffmpeg 时执行通过。
- ColorGrading：16 MiB LUT 读入上限、8 条/12 MiB LRU 缓存、每模块 8 活跃层；Video：全局 FFmpeg 并发 2、队列 16、等待 60 s、缓存 64 条/256 MiB、单 RT ≤ 8,294,400 像素、全局 8 RT/128 MiB、每会话 16 表面、仅可信 PATH 绝对路径 ffmpeg；NoiseField：全局 12 层/256 MiB 估算 RT。
- **证据边界**：Unity 端 RT/资源实际分配与淘汰在无头策略测试中只验证常量/记账/决策，未做长时间 GPU VRAM 压测；估算字节不是 OS 硬配额。TrustGate 的 TOFU、撤销需重启、资源预算、`Native`/Unity 版本绑定等已在 [KNOWN-ISSUES](../../KNOWN-ISSUES.md) 与 [SECURITY](../../../SECURITY.md) 披露。
- Studio/MCP 不提供 `simulate_script`，无 Node vm 脚本执行工具/环境变量逃生口；`workspace.ts` 仅使用 `new Script` 做语法解析，从不调用 `runIn*` 执行包 JS。MCP 15 工具/2 prompts/6 resources 基线通过。

## 8. 已知未覆盖 / 诚实边界

- 三个官方包 `BlackHole`（`blendMode/maskingType/maskingTarget`）、`Video`（`maskingType/maskingTarget/syncFloorDepth`）、`NoiseField`（`blendMode`）的 `hideNative` 是明确规范边界：自定义渲染器未实现这些原生语义；未声称所有原生字段已归还。普通载体不再被宿主强制隐藏 `decorationImage/maskingTarget`，`native-e2e` 与 `star-mask-*` 已验证相关字段/可见性状态。
- 旧 2.0/2.1 迁移用真实旧包指纹派生的旧格式夹具（非旧 Core 实际保存谱）；`rc.1` 是历史预发布、不支持，不在白名单，旧 rc.1 谱含官方事件行需删除重加或显式迁移。
- 无人工 OS 鼠标点击录像；有真实可见窗口 Inspector 状态断言与非黑截图。
- 无代码签名证书/SLSA 声明；发布以 SHA-256 校验和与 GitHub 资产摘要为准；没有 SBOM/签名附件。
- 真实游戏仅在 Windows x64 r152/UMM 0.33.0.0 验证；其他平台/版本未承诺。未来 ADOFAI/Unity 更新只围绕 Contract 1 做两端适配。

## 9. 复验入口

- `tools/test_game.ps1 -GameDir <real game> -CoreZip <PEV.Core-3.0.0.zip> -LegacyDir dist/release-2.0.0 -Output <new dir>`
- `tools/test_noise_probe.ps1 -GameDir <real game> -CoreZip <PEV.Core-3.0.0.zip> -EventDir <dir with 7 .event> -Output <new dir>`（可加 `-Modes native-e2e -VisibleWindow` 复现 UI 截图；本机真实枚举目录由脚本自动在输出目录生成、只作为本地打包输入，不随发布物分发）
- 校验和：对 `release-SHA256SUMS.txt` 每行 `<SHA256> *<file>` 用 `Get-FileHash`/`sha256sum` 对照 9 个封存构件。
