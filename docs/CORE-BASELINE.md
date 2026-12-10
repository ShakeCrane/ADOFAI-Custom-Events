# PEV Core 长期基线审计

2026-12-10，Windows，ADOFAI r150，Unity Mod Manager，.NET Framework 4.8。起点为 `94706b3`，工作区的 API 3 和配套测试独立提交为 `706edec`。基线候选仍在验证。验收标准是已有谱面可逆、自定义代码只影响所属谱面、单个包出错后其他包仍能运行，第三方可以查询当前宿主支持的能力。

## 问题与处理进度

| 优先级 | 可复查场景和影响 | 证据或进度 |
|---|---|---|
| P0 | 同时保存启用与停用的普通自定义事件会丢失停用项。只有停用项时可能写出数字事件类型。 | [LevelStorage.Bake](../src/PEV.Core/Storage/LevelStorage.cs) 已回写所有绑定行和 active、visible、locked 标记，实机通过 |
| P0 | 旧装饰参数与原生 tag、decorationImage 重名会改写原生行。p 为数组时重存后丢失原值。 | [两种载体](../src/PEV.Core/Storage/EventInstanceData.cs) 共用解析器，只同步清单声明项，保留未知字段。实机通过 |
| P0 | 辅助 LevelData.Decode 成功会清空正在编辑的谱面绑定并重建运行时。 | [DecodePatch](../src/PEV.Core/Plugin.cs) 已按当前关卡对象隔离，辅助谱面单独记录依赖，实机通过 |
| P1 | 切谱后相同 UID 和参数可能复用上张谱面的全屏脚本。停止试玩后旧 API 的脚本可能残留。 | [运行宿主](../src/PEV.Core/Scripting/RuntimeHost.cs) 已统一按当前谱面和试玩状态驱动，切谱清理预览，场景退出释放绑定。格位时钟等有效时间，单行初始化失败后继续处理其他行 |
| P1 | 同格生成两条 SetConditionalEvents 会触发游戏内部字典重复键。零速及无界 RepeatEvents 可破坏原生时序或放大编译工作量。 | [谱面编译入口](../src/PEV.Core/Scripting/GameChartPreparation.cs) 按回调整批验证，冲突时原谱和先通过的批次优先，限制见 SDK |
| P1 | 打包器与运行时对版本类型、保留名称、声明字段的接受范围有差异。API 3 原生事件查询还会列出写入口禁止的字段。 | [清单](../src/PEV.Core/Model/EventManifest.cs)和[游戏接口](../src/PEV.Core/Scripting/GameApi.cs)，待修复 |

## 已执行验证

- 修复前 Release 与 IncludeDiagnostics 构建均为 0 错误、0 警告。打包器 29 项、分发结构 1 项通过。
- 独立游戏副本加载当前 API 3 测试包和 `1671903` 的 Video.event，实机 19 项通过，含画面、歌曲时钟、输入、判定、计分、原生事件和装饰清理。判定使用诊断入口触发。
- 修复前 [ChartHarness](../src/PEV.Core/Diagnostics/ChartHarness.cs) 实机 13 项通过、6 项失败。新增的停用项两例、未知字段、损坏载体、辅助解码均复现，辅助解码还引发原有导出后绑定检查失败。
- 修复后同一套 19 项全部通过，包含缺包占位、撤销拷贝、原生归档、跨目录同 ID 包、旧谱面和空目录。
- API 3 与旧视频包扩展回归 21 项全部通过。遍历已公开的原生事件和装饰，检查分阶段可写字段，验证非法参数拒绝和编译只读语义。
- 核心及噪域实机 158 项通过，包含编译批次冲突回滚、脚本限额、设置、资源清理与 GPU 回退。隐藏进程未触发 UMM OnGUI，跳过 1 项。

## 接口范围

现有 schema 1–5、API 1–3 的生命周期、参数和时钟定义见 [SDK](EVENT-SDK.md)。审计覆盖同目录发现、注册、编辑、双载体、依赖导出、脚本、运行时、游戏编译及资源回收。菜单、原生结算界面、任意本机音频加载仍属未来扩展。多 GPU、人工鼠标交互、所有第三方组合需要各自验证。
