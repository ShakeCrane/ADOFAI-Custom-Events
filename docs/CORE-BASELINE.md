# PEV.Core 2.0 极简微内核基线与验收报告

> **3.0 已取代其中 pev2 存储与旧层级边界**：旧 [FINAL-LTS-VERDICT.md](./FINAL-LTS-VERDICT.md) 与 [LTS-SPEC.md](./LTS-SPEC.md) 均已撤回/降为历史快照，不再作为验收依据。当前唯一最高契约是 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md)，支持环境与未闭合项见 [SUPPORTED.md](./SUPPORTED.md)、[KNOWN-ISSUES.md](./KNOWN-ISSUES.md)。

> **历史记录（2.0）**。当时的 [2.1.0 技术决议](./LTS-DECISION.md) 与 [验收记录](./LTS-VERIFICATION.md) 也均已成为历史资料；当前唯一最高契约是 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md)，当前状态见 [SUPPORTED.md](./SUPPORTED.md) 与 [KNOWN-ISSUES.md](./KNOWN-ISSUES.md)。以下数字仅适用于当时的构建。

> **架构里程碑**：从 1.0「内置专用子系统」重构为 2.0「**零具体功能极简微内核 + 独立契约 `PEV.Contracts` + 严格单包自包含 `.event`**」。
>
> **稳定与冻结边界**：对外长期稳定并冻结 **v2 公共契约（`PEV.Contracts`）与持久化存储语义（`@PEV2` / `pev2:` / `pev` schema 2）**；ADOFAI 私有方法 Harmony/反射宿主适配层与安全边界保持薄壳可维护，不承诺在游戏大版本改动后一行不改。

---

## 一、纯净度与结构规模

| 指标 | PEV.Core 1.0.0 | PEV.Core 2.0.0 | 说明 |
|---|---:|---:|---|
| 非诊断源文件数 | 95 | **45** (+ 7 契约文件) | 业务与专用渲染 100% 移出核心 |
| 非诊断 C# 总行数 | 21,191 | **10,245** (+ 802 契约行) | 含严格数据保真、双轮第三方审计加固与资源作用域隔离 |
| 业务语义词命中数 | 数百处 | **0（`tools/test_v2_suite.py` 门禁）** | 仅检测词表，核心纯净度由零业务引用与契约边界共同保证 |
| Unity 视频模块依赖 | 引用 `UnityEngine.VideoModule` | **已移除**（仅 `Video.event` 自带） | 内核不知何为视频 |
| `.event` 形态 | 仅 JS + 声明式 DSL | **双档**：轻量档（JSON+JS）+ 原生档（内嵌 C# `.dll`） | 零天花板扩展 |

---

## 二、七大正交物理接触面（`PEV.Contracts` v2.0）

`PEV.Contracts.dll`（7 个文件，802 行）**零 Harmony、零 Jint、零 `Assembly-CSharp` 依赖**，覆盖自定义事件与 ADOFAI 宿主交互的全部 7 个正交物理界面，并通过 `ICoreServices.TryGetExtension<T>` 为未来扩展预留非破坏式通道：

1. **持久化与身份面（`PEV.Contracts.Storage`）**：`EditorComment(@PEV2)` + `AddDecoration(pev2:)` 原版安全寄生、两遍法 UID 唯一化（保证原件永不丢 UID）、占位符复制保留未知字段并写入新 UID、`IPackageMigrator` 跨版本显式迁移（含同名类型参数重命名）、禁止装饰声明保留载体字段、默认空 `tag`。
2. **包、资产与信任网关面（`PEV.Contracts.Packages`）**：严格扫描当前谱面目录、禁止包间依赖、递归拒绝嵌套符号链接/目录联接与重复 ZIP 条目、锁定验证字节后加载程序集；未知原生 `.dll` 弹一次 SHA-256 确认并标明是否被当前谱面使用，磁盘持久化失败时回滚内存信任状态。
3. **编辑器、自定义控件插槽与 Undo/Redo 事务面（`PEV.Contracts.Editor`）**：`IEditorHost` 提供 `ResourceOwnerId`、`BeginTransaction`（原生 `SaveStateScope`）、增删移选、标签/启用状态修改与批量复制；`scnEditor.UndoOrRedo` 原子回滚并回调 `IInspectorWidget` 与 `IEditorPreviewSession`。
4. **时间轴与确定性状态机面（`PEV.Contracts.Lifecycle`）**：`IRuntimeSession` 携带独立实例级 `ResourceOwnerId`（`@rt-N` / `@compile-N`）与 `IsCompileOnly`，彻底隔离编译期临时运行时与主运行时资源；`RewindContext` 区分 `ExitPlayMode` / `Restart` / `CheckpointRewind`；支持负 `angleOffset` 提前触发。
5. **游戏领域桥接面（`PEV.Contracts.Game`）**：`IGameBridge`（轨道、节拍时钟、星球、统计、装饰、输入、按 Owner 管理的 `IGameSignals`、线程重入保护的 `IJudgmentInterceptor`、按 UID/Tag 变换写接口与编译期原生事件事务）。
6. **视听与叠加输出面（`PEV.Contracts.Output`）**：`IDecorationVisualHost`、`ICameraPassHost`（按实例 Owner 隔离并异常熔断透传）、`IAudioHost`、`IOverlayHost`。
7. **执行与多事件冲突仲裁面（`PEV.Contracts.Arbitration`）**：`ICameraArbitrator` 增量叠加、`IControlArbitrator` 有界优先级栈、`ResourceScopeRegistry` 统一按 Owner 回收全部 7 个宿主（含 `GameSignalsHost`），以及轻量档 Jint 沙箱（内存/语句/超时/JSON 深度与字节预算）。

---

## 三、官方 7 个自包含 `.event` 2.0 事件包（全部脱离内核）

| 事件包 | 档位 | 包含入口 | 自包含能力说明 |
|---|---|---|---|
| `CameraWarp.event` | 轻量档（JS） | `pev.camera-warp` | 原生闪光缓动 + 相机增量震动（零信任弹窗） |
| `ScreenShake.event` | 轻量档（JS） | `pev.screen-shake` | 目标格 BPM 变速震动（零信任弹窗） |
| `Pulse.event` | 轻量档（JS） | `pev.pulse` | 首尾平滑淡入淡出脉冲叠加（零信任弹窗） |
| `BlackHole.event` | 原生档（C#） | `pev.black-hole` | 引力透镜装饰（`BlackHole.shader` + GPU/CPU 双路自包含） |
| `ColorGrading.event` | 原生档（C#） | `pev.color-grading` | 全屏调色 Pass（独立实例作用域）+ `.cube` LUT + 自定义 UGUI/IMGUI 面板 + Undo/Redo |
| `Video.event` | 原生档（C#） | `pev.video` | 装饰视频播放 + 裁剪/循环/末帧保持 + DSP 时钟与原曲静音仲裁（仅信任系统 PATH FFmpeg） |
| `NoiseField.event` | 原生档（C#） | `pev.noise-field` + `pev.noise-field-state` | 独立多实例噪域 GPU 计算 + 标签状态切换 + 10→20 批量复制自愈 |

---

## 四、三层自动化与实机验收成绩（ADOFAI r150 + Unity 6000.3.25f1）

- **编译**：`PEV.Contracts`、`PEV.Core`（正式版 & 诊断版）、全部 4 个原生 `.event` 模块、`PEV.Core.Tests` 均为 **0 错误、0 警告**。
- **纯净度门禁与打包测试（`python tools/test_v2_suite.py`）**：**6 / 6 通过**（`PURITY_HITS = 0`，7 个 `.event` 包校验通过 + 4 项负例拦截）。
- **无头核心单元测试（`dotnet run --project tests/PEV.Core.Tests/PEV.Core.Tests.csproj -c Release`）**：**34 / 34 通过**（无需启动 Unity，2 秒内回归三轮独立审计发现的全部核心不变量）：
  - S1–S12：编译期临时运行时与编辑器预览作用域隔离、`GameSignalsHost` 按 Owner 故障回滚、`IPackageMigrator` 跨版本同类型参数重命名、占位符复制新 UID 落盘、两遍法逆序保原件 UID、判定拦截器重入保护、`TrustGate` 写入失败回滚内存信任、`RewindContext` 区分退出/重开/检查点、嵌套目录联接与重复 ZIP 条目拒绝、Jint `setControl` JSON 深度限制与有界控制栈、零参数清单严格校验与 `SnapshotReader` 类型解析
  - A1–A14（第三轮独立审计 14 项反例全量回归）：跨谱剪贴板提供者隔离（A1）、受信升级且具匹配迁移器时原子迁移（A2）、零编辑超范围 `Int32` 无损占位保护（A3）、`ReconcileActiveIndex` 后过期编辑句柄自动失效（A4）、失败迁移不改写原始 v1 载荷（A5）、成功迁移原样保留未触碰嵌套 JSON 对象（A6）、`Bake` 双向完整性校验禁止活事件静默丢失（A7）、故障判定拦截器回滚修改（A8）、工厂返回 `null` 立即清扫已注册资源（A9）、`IInspectorWidget` 工厂获得独立作用域 `ResourceOwnerId`（A10）、schema 2 `pev.packages[i]` 扩展字段无损往返（A11）、缺包 `CopyShallow` 拦截降级为可移植 `@PEV2` 注释（A12）、角度制判定补丁按宿主弧度公式与顺逆时针符号换算（A13）、注册表清空后拒绝保存裸虚拟数字 `eventType`（A14），以及 `CoreServices` 扩展注册与只读能力包装（F21）、`SetOrReplaceOverride` 排序保句柄（F34）
- **真实 ADOFAI r150 实机回归（`V2Harness`）**：**23 / 23 全部通过，0 失败**：
  - `V2-BOOT-PURE`、`V2-EDITOR-READY`
  - `V2-TRUST-GATE-BLOCK`、`V2-TRUST-GATE-APPROVE`
  - `V2-DECORATION-PANEL-CLEAN`、`V2-DUPLICATE-10TO20`、`V2-UNDO-REDO-ATOMIC`
  - `V2-CAMERA-ARBITRATION`、`V2-CAMERAPASS-ISOLATION`、`V2-AUDIO-DUCK-ARBITRATION`
  - `V2-CONTROL-ARBITRATION`、`V2-CONTROL-ENFORCE-LIVE`、`V2-CONTRACTS-EXTENDED`
  - `V2-INSPECTOR-UGUI-SLOT`、`V2-JS-SANDBOX-BUDGET-ISOLATION`、`V2-CHART-EXPORT-DISCOVERY`
  - `V2-S1-COLORGRADING-PASS-SURVIVES-COMPILE`（实机证实 `ColorGrading` Pass 在 `ApplyEventsToFloors` + `Play()` 后存活）
  - `V2-S2-SIGNALS-FAULT-ROLLBACK`（实机证实运行时故障时信号订阅自动清零）
  - `V2-ALL7-LIVE-PLAY-AND-REWIND`
  - `V2-PLAYMODE-IDLE-PKG-ISOLATED`、`V2-PLAYMODE-SCNGAME-TRUST-RELOAD`（含 `scnGame` 模式下 `cgPasses=1` 存活断言）
  - `V2-UNLOAD-CLEAN`、`V2-A12-LIVE-HARMONY-COPYSHALLOW`（实机 Harmony 证实卸载清空注册表后 `CopyShallow()` 降级为可移植 `@PEV2` 占位符且零异常）
