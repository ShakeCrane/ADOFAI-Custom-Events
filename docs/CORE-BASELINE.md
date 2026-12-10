# PEV Core 长期基线审计

2026-12-11 冻结为 **`core-baseline-api3-r150`**。核心实现提交为 `ef9fb09554402a1e6381573777e173e7abbfe7e9`。本次修复了停用项丢失、旧参数覆盖装饰和辅助解码破坏当前谱面绑定等问题。最终实机回归 283 项通过、0 项失败、1 项跳过，另有 31 项 Python 测试通过。

本次审计从 `94706b3` 开始。原工作区 API 3 和配套测试归入 `706edec`，复现用例在 `1e42c17`，存档修复在 `4a9dd43`，运行时与编译修复在 `3939777`，包校验和参数修复在 `ef9fb09`。

## 如何依赖这条基线

- 事件开发默认依赖此标签。新增玩法先通过包内脚本、参数和资源组合实现。需要更新 Core 时单独提交并重新验证，用新标签记录下一条基线，长期保留本标签及对应提交。
- `src/PEV.Core` 的 Git 树为 `5df17d7c28fd3dabdde3c338a59b11c577a63b21`。可用 `git rev-parse core-baseline-api3-r150:src/PEV.Core` 核对，或用 `git diff core-baseline-api3-r150 -- src/PEV.Core` 比较后续变动。
- 原生环境为 Windows、ADOFAI r150（`2de2e57`）、Unity 6000.3.25f1、D3D11、RX 6750 GRE、Unity Mod Manager、.NET Framework 4.8。脚本依赖按 [还原脚本](../tools/restore_dependencies.py) 固定为 Jint 4.17.0 和 Acornima 1.7.0。
- 本机验证的正式版 `PEV.Core.dll` SHA-256 为 `C13D622C959F25568E38F586F353D72DE4AB3C51E9EE2C3A76E564B667FD9A00`。此值标识本次产物，跨机器复核源码用 Git 树。

## 已修复的问题

| 优先级 | 可复查场景和影响 | 证据或进度 |
|---|---|---|
| P0 | 同时保存启用与停用的普通自定义事件会丢失停用项。只有停用项时可能写出数字事件类型。 | [LevelStorage.Bake](../src/PEV.Core/Storage/LevelStorage.cs) 已回写所有绑定行和 active、visible、locked 标记，实机通过 |
| P0 | 旧装饰参数与原生 tag、decorationImage 重名会改写原生行。p 为数组时重存后丢失原值。 | [两种载体](../src/PEV.Core/Storage/EventInstanceData.cs) 共用解析器，只同步清单声明项，保留未知字段。实机通过 |
| P0 | 辅助 LevelData.Decode 成功会清空正在编辑的谱面绑定并重建运行时。 | [DecodePatch](../src/PEV.Core/Plugin.cs) 已按当前关卡对象隔离，辅助谱面单独记录依赖，实机通过 |
| P1 | 切谱后相同 UID 和参数可能复用上张谱面的全屏脚本。停止试玩后旧 API 的脚本可能残留。 | [运行宿主](../src/PEV.Core/Scripting/RuntimeHost.cs) 已统一按当前谱面和试玩状态驱动，切谱清理预览，场景退出释放绑定。格位时钟等有效时间，单行初始化失败后继续处理其他行 |
| P1 | 同格生成两条 SetConditionalEvents 会触发游戏内部字典重复键。零速及无界 RepeatEvents 可破坏原生时序或放大编译工作量。 | [谱面编译入口](../src/PEV.Core/Scripting/GameChartPreparation.cs) 按回调整批验证，冲突时原谱和先通过的批次优先，限制见 SDK |
| P1 | 打包器与运行时对版本类型、保留名称、声明字段的接受范围有差异。原生事件查询还会列出写入口禁止的字段。 | [清单](../src/PEV.Core/Model/EventManifest.cs) 校验字段类型、保留名和路径，拒绝重名 ZIP 条目。[游戏接口](../src/PEV.Core/Scripting/GameApi.cs) 按编译和运行阶段列出可写字段及预算 |
| P1 | 参数省略 default 后，即使已在原生面板输入，旧实现也会漏读。嵌套 JSON 进入 JS 可能被枚举为数组。 | [参数物化](../src/PEV.Core/Storage/EventInstanceData.cs) 跟踪全部声明名，预览与运行共用读取逻辑。新增用例验证无默认值编辑、扩展字段、日期字符串和嵌套对象 |
| P1 | 旧谱面或子关卡只有载体时，导出可能漏带可唯一定位的包。声明文件和媒体也曾走不同路径检查。 | [原生导出](../src/PEV.Core/Editor/ChartExport.cs) 补入唯一匹配包，显式声明使用同目录资产校验。子目录媒体仍需作者使用保留目录的归档 |

## 从事件包到游玩的契约

| 阶段 | 第三方作者可以依赖的行为 | 边界与排障入口 |
|---|---|---|
| 发现与注册 | 同目录扫描，主入口和子入口共同校验，按 ID 及声明文件名消歧。每次切谱清理脚本、图标和面板 | 文件名冲突、缺包、版本问题查看 [ChartPackages](../src/PEV.Core/Loading/ChartPackages.cs) 和 `pev-core.log` |
| 编辑与保存 | 普通事件通过 `@PEV1` 编辑器注释保存，装饰使用原生 AddDecoration 和 `pev1:`。复制分配新 UID，撤销按原 UID 找回绑定 | 旧版未知键保留。装饰的额外控件共享原生面板，跨包同名参数仍可能冲突 |
| 编译 | API 3 声明 `prepareChart` 后可以在计算时序前返回原生事件，编译结果仅参与当前计算 | 单回调 1024 行、全谱 8192 行、单条生成的 RepeatEvents 最多重复 1024 次。复杂叠加的实际开销还取决于命中标签的行数 |
| 脚本运行 | schema 1–5、API 1–3。每个放置实例独立运行，按歌曲零点或格位时间启动。暂停停止更新，明显回退重建，退出释放 | `ctx.beat` 按基础 BPM 推算。跨变速场景用格位时间与拍位。Jint 语句、时间和递归预算按调用生效，整张谱面的总耗时与实例数相关 |
| 游戏接口 | `game.describe()` 枚举 14 个查询域、20 个覆盖属性、11 条命令、13 类通知、12 个可返回判定。24 种即时事件、49 种编译事件、4 种装饰 | `game.read("nativeEvent", {type})` 查询分阶段字段。输入、判定和计分回调同步只读。命令和即时事件按操作 ID 接收结果 |
| 呈现与资源 | 通用图形、标签、视频、全屏阶段、区域和计算资源由宿主管理。事件包提供脚本与素材 | 高级渲染角色仍与构建相关。视频兼容转换依赖本机 FFmpeg，完整参数与单位见 [SDK](EVENT-SDK.md) |

## 验证记录

修复前的 [ChartHarness](../src/PEV.Core/Diagnostics/ChartHarness.cs) 在同一游戏副本上 13 项通过、6 项失败。新增的两种停用项、未知装饰字段、损坏载体、辅助解码均复现，辅助解码还引发原有导出后绑定检查失败。下表仅统计最终代码的结果。

| 实机套件 | 通过 | 验证范围 |
|---|---:|---|
| ChartHarness | 19 | 上述 6 例、缺包与恢复、撤销拷贝、原生导出、跨目录同 ID 包和空谱面 |
| ReviewHarness | 161 | 编译冲突回滚、参数和脚本边界、设置、资源清理、噪域、CPU 与 GPU 路径。另跳过 UMM OnGUI 1 项 |
| CGProbe | 31 | 全屏调色、面板、曲线、LUT 和多层合成 |
| VideoHarness | 51 | 视频编辑、时钟、预览、媒体兼容与清理 |
| VideoPlayHarness | 21 | API 3 与 `1671903` 的 Video.event 同谱，真实渲染读到 448 个彩色像素，媒体从 1.17 秒推进至 2.90 秒。遍历公开类型的字段查询，抽测写入、计分、HUD 和装饰。判定通过诊断入口触发 |

Release 和 IncludeDiagnostics 构建均为 0 错误、0 警告。打包器 30 项、分发结构 1 项通过。6 个示例包与 API 3 测试包均通过 `--check`。按仓库示例版本 0.7.1 试打包，验证 ZIP 完整性、DLL 与依赖逐字节一致、诊断代码及事件包隔离。独立解压正式包后启动游戏，UMM 报告 Active，Harmony 成功安装，空目录注册 0 个事件。配套源包为 NoiseField 1.35.0、Video 1.1.0、ColorGrading 1.1.0。

## 验证边界

隐藏进程跳过 UMM 设置界面的真实鼠标操作。对全部原生类型的检查覆盖字段发现，具体行为抽测 Flash、ScaleMargin、AddText 等。多 GPU、大规模并发事件、不同游戏版本、任意第三方包组合以及人工多人输入仍需专项验证。运行日志还记录了 Discord 初始化失败和场景切换时的 DOTween 警告，未观察到它们导致本次断言失败。

当前扩展点见 [SDK](EVENT-SDK.md) 和 [核心与事件包边界](CORE-BOUNDARY-AUDIT.md)。菜单、原生结算界面与任意本机音频加载仍需新增适配器。未来扩展应明确查询、写入阶段、冲突顺序、撤销时机和旧版降级行为，并保留旧谱面的回归样本。
