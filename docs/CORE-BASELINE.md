# PEV Core 1.0.0 深度审计与永久基线报告

> 本文档是 **PEV.Core 1.0.0 稳定版**的唯一权威架构基线、全仓代码审计记录与理论边界报告，替代此前分散的 `TECHNICAL-BASELINE.md`、`CORE-BOUNDARY-AUDIT.md` 与 `NOISEFIELD-RELEASE-VALIDATION.md`。

- **稳定版基线标签**：`v1.0.0` / `core-baseline-v1.0.0-r150`（旧基线 `core-baseline-api3-r150` 永久保留供历史追溯）
- **核心源码树（`src/PEV.Core`）**：`d20529c10fdccef458b730f8d84cf358a733c4da`（可用 `git rev-parse core-baseline-v1.0.0-r150:src/PEV.Core` 核对）
- **正式版 `PEV.Core.dll` SHA-256**：`BB68725D6A5D418893B130E512345FC896D8067363FDD1D09805A30E686EF7B5`
- **验证环境**：Windows、ADOFAI r150（`2de2e57`）、Unity `6000.3.25f1`、D3D11、Unity Mod Manager `0.32.5.0`、.NET Framework 4.8、Jint `4.17.0`、Acornima `1.7.0`（按 [restore_dependencies.py](../tools/restore_dependencies.py) 锁定）
- **最终验收**：5 组隔离实机回归 **313 项通过、0 项失败、0 项跳过**；Python 打包与发布测试 **31 项通过**；Node 示例事件测试 **16 项通过**；正式版 ZIP 冷启动验证通过；Release 与 Diagnostics 双配置 **0 错误、0 警告**。

---

## 1. 本次 1.0.0 全仓深度审计与修复总览

本次审计逐行通读了 `src/PEV.Core` 全部 93 个非诊断 `.cs` 源文件（存储、编辑器接入、注册与面板、包加载、脚本沙箱与 API 3、全屏调色/LUT/曲线、视频解码管线、GPU/CPU 区域渲染与后台并发 Worker），以「零潜在崩溃、零数据丢失、零身份串扰、零界面泄露」为目标，按 5 个原子提交完成修复：

| 阶段与提交 | 覆盖模块 | 修复的关键缺陷 |
|---|---|---|
| 阶段 1 `7acd676` | 存储、装饰载体、编辑接入、清单与参数校验 | 修复装饰复制后共享 `uid` 导致 10→20 复制只显示后 10 个的核心缺陷：新增 `LevelStorage.EnsureUniqueIdentities` 强制全谱 1:1 唯一身份映射并覆盖 `AddDecoration`/`PasteDecorations`/`UndoOrRedo`/预览/运行/保存全链路；支持跨重载剪贴板粘贴从 `maskingTarget` 自动恢复；将默认装饰标签从 `"pev"` 清空为 `""`；强制在面板中隐藏 `decorationImage`/`maskingTarget`；支持多装饰包同名自定义参数 `PanelKey` 隔离与同谱面重复 `decorationMarker` 冲突检测；修复 `CultureInfo.InvariantCulture` 数值解析、枚举大小写与合法性校验、`EventInstanceData.Set` 写入 Unity `Vector2` 序列化崩溃、可变集合默认值浅拷贝、中文本地化回退与参数范围校验 |
| 阶段 1 实机追加 `003eaec` | `LevelStorage`、`ChartEventPalette`、`NoiseFieldRenderer` | **实机多选复制测试捕获的致命 P0**：原实现向 `LevelEvent.data` 写入内部键 `"__pevUid"`，而原版 `InspectorPanel.ShowPanel` 在多选 2 个及以上装饰时会遍历 `GetData().Keys` 并索引 `info.propertiesInfo[key]`，直接抛出 `KeyNotFoundException` 并中断批量复制。已彻底移除 `__pevUid`，改为 `ConditionalWeakTable` + `LevelEvent.Copy()`/`CopyShallow()` 后置钩子零污染传播引用，并在多选合成事件（`isFake`）上同步隐藏内部载体字段；同时放宽 `frameRequest` 首次冷编译超时至 250 ms |
| 阶段 2 `595613d` | 脚本沙箱、运行时生命周期、API 3、内置效果与相机 | Jint 引擎加固：`32 MB` 内存上限、`65536` 数组上限、`200 ms` 正则超时、释放时调用 `Engine.Dispose()`；统一 `JsonBoundary` 强制 `1 MB` 长度、`MaxDepth = 32` 与非有限浮点转 `null`；移除全局 `__hostFx`/`__hostGame` 暴露并禁止初始化前调用 `fx.*`；用 `IsCallable()` 校验回调、`Reinitialize()` 重置故障与旧作用域、`dispose()` 在只读保护下执行；`Start_Rewind` 补齐确定性回退标记（修复 <50 ms 短回退不重置）；API 3 校验 `Int`/`Vector2`/`Tile`/非 int 枚举底层类型、深度限 16、防空引用、全作用域配额（256 装饰/256 原生效果/256 连续效果/64 HUD/256 标签值）与完整 `DestroyAll()`；修复 `ShakeHost` 增量偏移不锁死移动相机、`GameCamera`/`Placement` 透视与 `CameraRatio` 计算 |
| 阶段 3A `5297c1c` | 全屏调色面板、后处理管线、LUT/曲线、视频解码 | 修复 `ScreenEffectPanel` 写入 `Vector2` 崩溃、曲线拖点越界/对角线坐标错误/16 点上限/色轮拖拽支持与 UID 选中追踪；修复 `ScreenEffectPipeline` 忽略 `ScreenEffectSpec.Pass`、异常时临时 RT 泄漏、Scopes 改为采样调色后输出、非活跃相机重建死循环、永久 `Replaced` 锁死及外部 `.cube` 热更新戳检查；修复 `LutCache` 64³ LUT 浮点计数上限（`786432`）与 UTF-8 BOM 解析；修复 `CurveBake` 未排序控制点被误丢弃；修复 `VideoSurface`/`VideoMedia` 独立延迟销毁泵、高刷显示器时钟迟滞（暂停零延迟冻结）、非拥有/暂停态静音防串音、无损 remux 播放失败自动降级 H.264 转码、Windows 命令行反斜杠转义及退出/卸载时强杀残留 FFmpeg 进程 |
| 阶段 3B `8028628` | GPU/CPU 区域管线、合成器与后台并发 Worker | 修复 `VectorCompute.Raster` 在 `scale != 1` 时 X 轴未缩放与旋转剪切缺陷；修复 `SpriteCompositor` 按 `(layerIndex, shader)` 隔离材质、`Hide()` 零缩放同步隐藏（彻底解决忽略顶点 `COLOR` 的 `GrabPass` 着色器如黑洞产生双影问题）、`SyncCamera` 同步活跃组防相机拖影；新增 `GpuGraphDefinition.FitViewport` 避免 4K 视口超过 1M 像素预算直接永久故障；修复 `DecorationBridge` 先算 `lossyScale` 再判折叠、`NoiseFieldGpuPlan` 跳过零尺寸折叠装饰不触发永久故障；修复 `GroupScriptRunner` 主线程序列化防并发读 `JObject` 与代际丢弃；修复 `BakedFrameCache` 线程安全释放 `CTS` 及 Release 下 `makeNoLongerReadable: true` 减半内存；修复 `ShaderBundleCache`/`PackageImageCache`/`ResourceGroupStaging` 销毁与重建健壮性 |

> 历史基线 `core-baseline-api3-r150`（`ef9fb09`）已修复的停用事件丢失、旧参数覆盖原生装饰、辅助解码清空绑定、切谱残留、`SetConditionalEvents` 同格冲突等 8 组问题全部继承并在本次回归中持续验证。

---

## 2. 深度架构与理论边界分析

本节从第一性原理回答五个决定 Core 能否长期冻结的核心问题。

### 2.1 核心如何实现能力（四层编织架构）

1. **原生双载体层（Persistence Layer）**：不新增任何原生事件枚举或谱面字段，仅利用原版 `EditorComment`（`@PEV1`）与 `AddDecoration`（`decorationImage = pev/<marker>` + `maskingTarget = pev1:`）承载版本化 JSON 载荷，谱面依赖记录在顶层 `pevEvents`。
2. **零污染编辑编织层（Editor Weaving Layer）**：通过 Harmony 在 `LevelData.Decode`/`Encode`、`LevelEvent.Copy`/`CopyShallow`、`scnEditor.AddEvent`/`AddDecoration`/`CopyEvent`/`PasteDecorations`/`UndoOrRedo`、`PropertyInfo.CheckIfShown`、`scnGame.ApplyEventsToFloors` 等接缝处编织。实例绑定保存在独立的 `ConditionalWeakTable` 中，绝不污染 `LevelEvent.data`；扩展参数仅注册为带 `showIf` 且 `encode=false` 的运行时控件。
3. **实例隔离脚本沙箱层（Sandboxed Scripting Layer）**：每个放置的事件实例拥有完全独立的 Jint 4.17.0 引擎，关闭 CLR 互操作与动态字符串编译，仅通过 `JsonBoundary` 交换纯 JSON 数据，从根本上阻断跨实例原型链污染与宿主机逃逸。
4. **声明式宿主原语层（Host Primitives Layer）**：Core 仅暴露通用能力，事件包通过声明式资源与脚本自由组合：
   - 通用 2D 连续图形与瞬发效果（`fx.create`/`set`/`destroy`/`flash`/`shake`）
   - 深度感知区域与多后端管线（`fx.field`：装饰几何镜像 + 自定义 Shader/ComputeGraph + 后台受限 CPU/Vector Worker）
   - 时钟锁定视频表面（`fx.video`：原生解码 + 可选 FFmpeg 缓存兼容层）
   - 全屏后处理管线（`fx.screen`：自定义 Shader Pass、Fritsch–Carlson 单调曲线烘焙、1D/3D `.cube` LUT、浮点/向量/颜色 Uniform 与编辑器调色浮窗/示波器）
   - API 3 游戏状态与事件桥接（14 个查询域、20 个按时间/顺序叠层的属性覆盖、11 条操作队列命令、24 种运行时原生事件、49 种编译期原生事件、4 种运行时装饰生成、13 类游戏通知、3 类同步只读回调 `onInput`/`onJudgment`/`onScore`、以及 `game.hud` 叠加层）

### 2.2 是否自回归（Self-Regression / Idempotence / Self-Consistency）

核心在三个关键维度上实现了严格的**自回归与幂等闭环**：

- **存档自回归（Lossless Round-Trip）**：对任意合法谱面 $C$，满足 $\text{Decode}_{\text{Core}}(\text{Encode}_{\text{Vanilla}}(\text{Decode}_{\text{Vanilla}}(\text{Encode}_{\text{Core}}(C)))) \equiv C$。缺包、未知字段、未来高版本、停用事件与未解析载荷全部原样保留；任何历史重复 UID 谱面在重开时由 `EnsureUniqueIdentities` 自动收敛到唯一身份不动点。
- **时序自回归（Clock-Driven Determinism）**：运行时不累积帧间 delta，每个实例的视觉与媒体状态均由绝对歌曲时钟 $t = t_{\text{song}} - t_{\text{entry}}$ 确定性重算；暂停冻结时钟，回退或 `Start_Rewind` 销毁并按原参数干净重建，避免状态漂移。
- **编译隔离（Non-Mutating Overlay）**：API 3 的 `prepareChart` 仅在进入 `ApplyEventsToFloors` 前生成内存叠加层，不写回 `LevelData.levelEvents`，彻底消除“编译结果回写污染源谱面、二次打开再编译指数膨胀”的失控自回归。
- **刻意禁止的元自举**：`.event` 包不能修改 Core 自身、注册新的 Harmony 补丁或改写其他包的宿主权限。这是面向谱面分享场景必须守住的安全不变量。

### 2.3 是否图灵完备（Turing Completeness）

- **结论**：在有界资源模型下，PEV.Core 的事件执行环境是**有界图灵完备的（Bounded Turing-Complete）**。
- **计算能力**：每个实例运行完整的 ECMAScript（闭包、递归、动态对象/数组、跨帧持久堆内存、任意有限/无限状态机），能通过 `onGameEvent`/`onInput`/`onJudgment`/`onScore` 与 `game.read` 感知完整谱面与玩家输入流，并通过 `game.set`/`command`/`native`/`spawnDecoration`/`hud` 与 `fx.*` 对游戏世界与画面产生持续可观测的输出。
- **可停机安全围栏（有意为之的界限）**：为了保证任意恶意或有 Bug 的第三方事件包都无法卡死或崩溃游戏，Core 施加了确定性硬上限：

| 维度 | 硬限制 |
|---|---|
| 单次脚本调用 | `200,000` 语句 / `2,000 ms` 墙钟 / `64` 层递归 / `32 MB` 堆内存 / `65,536` 数组长度 / `200 ms` 正则超时 |
| JSON 跨界载荷 | 单次 `1 MB`、嵌套深度 `32` 层、非有限浮点自动序列化为 `null` |
| 后台控制/向量 Worker | 控制脚本 `8 MB` / `30,000` 语句；向量计算 `96 MB` / `50M` 栅格功 / `1.5B` 像素内核功 / 并发槽位 `max(1, CPU/2)` |
| 谱面编译 `prepareChart` | 单回调 `1,024` 行、全谱 `8,192` 行、单条 `RepeatEvents` 最多 `1,024` 次、总队列 `1,024` 项 |
| 每实例运行时对象配额 | `256` 运行时装饰 / `256` 即时原生事件 / `256` 连续图形 / `64` HUD 项 / `256` 标签值 / 同时最多 `8` 层全屏后处理 |

在此围栏内，任何有意义的游戏机制、交互逻辑、动画数学、物理/粒子/状态机、自定义计分与谱面生成逻辑都可完全表达；同时任意死循环、深递归、内存炸弹或畸形 JSON 都会在毫秒级被隔离熔断。

### 2.4 自我表达的极限（Hard Limits of Self-Expression）

在 1.0.0 冻结边界下，以下六类能力**超出当前通用原语范围**，属于明确已知的表达极限：

1. **轨道几何与全局关卡结构**：`prepareChart` 可在编译期注入 49 种原生事件，但不能动态增删砖块、改写 `angleData`/`pathData` 几何拓扑或修改关卡全局元信息。
2. **GPU 计算与渲染拓扑**：`GpuComputeGraph` 仅支持单一全局 2D 纹理分辨率（自适应缩放至 `≤ 1,048,576` 像素、`≤ 128 MB`）及 `rgba32uint`/`r32uint`/`rgba8unorm` 格式，不支持浮点 RenderTexture、1D/间接分派或跨帧持久 RWBuffer；`SpriteCompositor` 仅按原生 `SortingGroup` 绘制全屏正交片元，不支持自定义 3D 网格或任意多摄像机渲染管线。
3. **任意音频合成与独立音频流**：支持触发原生打击音（`playHitsound`）、调节主曲音量/静音及随视频播放音轨，不支持程序化 PCM 音频合成或独立加载任意外部音频文件。
4. **同步判定栈内的副作用**：`onInput`、`onJudgment`、`onScore` 在游戏同步判定栈内执行，严格只读且仅返回布尔值或判定枚举；如需据此触发画面或游戏指令，须在 `onGameEvent` 或下一帧 `update(t)` 中执行。
5. **非游玩场景扩展**：运行时仅在编辑器预览与关卡游玩场景中工作，不提供主菜单、选关列表、原生结算界面或联机协议钩子。
6. **宿主外系统交互**：沙箱严格禁止任意文件读写、网络通信、反射、原生插件加载与外部进程启动（仅 `VideoMedia` 在受限白名单内托管本机 FFmpeg 进行格式缓存转换）。

### 2.5 核心演进与冻结治理规则

- **长期冻结承诺**：`v1.0.0`（`core-baseline-v1.0.0-r150`）作为首个正式稳定基线长期冻结，后续所有事件开发默认只依赖该基线，不轻易修改 `src/PEV.Core`。
- **何时允许升级 Core**：仅当出现（a）影响正确性/稳定性的新发现内核缺陷，（b）多个独立事件包共同需要的新通用宿主原语（如浮点 RT 计算、独立音频轨、自定义网格原语），或（c）ADOFAI 官方大版本破坏性 API 变更时，才允许开启新一轮 Core 更新。
- **升级铁律**：永久保留 `core-baseline-api3-r150` 与 `core-baseline-v1.0.0-r150` 标签；每次升级必须通过全量实机回归、保持旧谱面与旧 API 1–3 向后兼容，并建立新的版本基线标签。

---

## 3. 1.0.0 最终验收证据

### 3.1 隔离实机回归（ADOFAI r150 + D3D11）

| 实机套件 | 通过 | 失败 | 跳过 | 覆盖范围 |
|---|---:|---:|---:|---|
| `ChartHarness` | 23 | 0 | 0 | 本地包加载、动态面板、**真实多选 10→20 `DuplicateDecorations` 独立身份与实时渲染**、面板净化与空默认标签、历史重复 UID 自愈、跨重载剪贴板恢复、停用项/混合保存、未知装饰字段保留、导出打包、缺包隔离与切换清理 |
| `ReviewHarness` | 168 | 0 | 0 | 编译原子回滚、旧 API 隔离、脚本预算与沙箱加固、`EventInstanceData` `Vector2` 规范化、64³ LUT + UTF-8 BOM、未排序曲线烘焙、`VectorCompute.Raster` 等比缩放、`JsonBoundary` 深度拦截、真实 GPU 噪域包与 CPU/GPU 回退 |
| `CGProbe` | 50 | 0 | 0 | 全屏调色着色器数值比对、曲线/色轮/LUT/HSL、多层 Replace/Stack 合成与生命周期清理 |
| `VideoHarness` | 51 | 0 | 0 | 视频编辑放置、保存重开 UID 一致性、时钟同步/暂停冻结/恢复、装饰镜像、媒体兼容与资源释放 |
| `VideoPlayHarness` | 21 | 0 | 0 | `scnGame` 实机游玩视频渲染与推进、API 3 全部 14 查询域/字段枚举/覆盖/命令/原生事件/编译期事件/HUD/动态装饰/输入与判定回调 |
| **实机合计** | **313** | **0** | **0** | **全项零失败、零跳过** |

### 3.2 自动化单测、打包与冷启动校验

- `python -B -m unittest discover -s tools -p 'test_pack_event.py'`：**30 项通过**
- `python -B -m unittest discover -s tools -p 'test_build_release.py'`：**1 项通过**
- `node --test tools/test_sample_events.js`：**16 项通过**（覆盖 7 个示例包、8 个事件入口）
- `tools/pack_event.py --check`：仓库全部 7 个 `.event` 源包校验通过
- 正式版 `PEV.Core-1.0.0.zip`：解压至隔离游戏副本独立启动，核实 UMM 报告 Active、`harmony patched`、`published 0 event types`，不含诊断代码及事件包，DLL 与构建产物 SHA-256 逐字节一致。

---

## 4. 已知外部验证边界

以下环境维度受限于本机单机测试条件，后续如面向多平台分发建议补充专项抽测：多显卡/多 GPU 架构（NVIDIA/Intel/集成显卡）、数百个并发重型着色器事件极限压力、ADOFAI 未来版本（r150 之后）的原生方法签名变动，以及多玩家联机输入场景。
