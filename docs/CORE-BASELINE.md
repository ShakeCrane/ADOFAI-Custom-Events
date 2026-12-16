# PEV.Core 2.0 极简微内核基线与验收报告

> **架构里程碑**：从 1.0「内置专用子系统」彻底断代重构为 2.0「**零具体功能极简微内核 + 独立冻结契约 `PEV.Contracts` + 严格单包自包含 `.event`**」。

---

## 一、纯净度与瘦身对比（1.0 → 2.0）

| 指标 | PEV.Core 1.0.0 | PEV.Core 2.0.0 | 变化 |
|---|---:|---:|---|
| 非诊断源文件数 | 95 | **42** (+ 7 契约文件) | **-55.8%**（54 个业务/DSL 文件 100% 移出） |
| 非诊断 C# 总行数 | 21,191 | **7,924** (+ 762 契约行) | **-62.6%** |
| 业务语义词命中数 | 数百处（`NoiseField*` / `Video*` / `ScreenEffect*` / `LutCache` / `CurveBake`） | **0（自动化纯净度门禁验证）** | **彻底零业务污染** |
| Unity 视频模块依赖 | 引用 `UnityEngine.VideoModule` | **已移除**（仅 `Video.event` 自带） | 内核不知何为视频 |
| `.event` 形态 | 仅 JS + 声明式 DSL | **双档**：轻量档（JSON+JS）+ 原生档（内嵌 C# `.dll`） | 零天花板扩展 |

---

## 二、七大正交物理接触面（`PEV.Contracts` v2.0 冻结契约）

`PEV.Contracts.dll`（7 个文件，762 行）**零 Harmony、零 Jint、零 `Assembly-CSharp` 依赖**，覆盖自定义事件与 ADOFAI 宿主交互的全部 7 个正交物理界面：

1. **持久化与身份面（`PEV.Contracts.Storage`）**：`EditorComment(@PEV2)` + `AddDecoration(pev2:)` 原版安全寄生、`ConditionalWeakTable` 零键污染、`LevelEvent.Copy()` 深拷贝快照、默认空 `tag`、强制隐藏 `decorationImage` / `maskingTarget`。
2. **包、资产与信任网关面（`PEV.Contracts.Packages`）**：严格扫描当前谱面目录、禁止包间依赖、统一 `IVirtualAssets`、Mono `.NET 4.8` 按 `(packageId, sha256)` 缓存程序集；首次遇到未知原生 `.dll` 时弹出一次事件名 + SHA-256 确认，同意后永久记入 `trusted-modules.json`，拒绝则保持安全只读占位。
3. **编辑器、自定义控件插槽与 Undo/Redo 事务面（`PEV.Contracts.Editor`）**：`IEditorHost.BeginTransaction` 包装原生 `SaveStateScope`，`scnEditor.UndoOrRedo` 原子回滚并回调 `IInspectorWidget` 与 `IEditorPreviewSession`。
4. **时间轴与确定性状态机面（`PEV.Contracts.Lifecycle`）**：`OnCompileChart` → `OnSessionStart` → `OnTrigger` → `OnFrameUpdate` / `OnLateUpdate` → `OnPauseChanged` → `OnRewind` → `Dispose`。
5. **游戏领域桥接面（`PEV.Contracts.Game`）**：`IGameBridge`（轨道、节拍时钟、星球、统计、装饰、输入、信号、受管写入与编译期注入）。
6. **视听与叠加输出面（`PEV.Contracts.Output`）**：`IDecorationVisualHost`、`ICameraPassHost`、`IAudioHost`（`scrConductor` DSP 时钟、FFT 频谱、受管音源、原曲压低仲裁）、`IOverlayHost`。
7. **执行与多事件冲突仲裁面（`PEV.Contracts.Arbitration`）**：`ICameraArbitrator` 增量叠加通道、`ICameraPassHost` 有序异常隔离链、`IAudioHost.RequestSongDuck` 最小增益合并、`IControlArbitrator` 优先级栈，以及轻量档 Jint 沙箱（`pev.*`）。

---

## 三、官方 7 个自包含 `.event` 2.0 事件包（全部脱离内核）

| 事件包 | 档位 | 包含入口 | 自包含能力说明 |
|---|---|---|---|
| `CameraWarp.event` | 轻量档（JS） | `pev.camera-warp` | 原生闪光缓动 + 相机增量震动（零信任弹窗） |
| `ScreenShake.event` | 轻量档（JS） | `pev.screen-shake` | 目标格 BPM 变速震动（零信任弹窗） |
| `Pulse.event` | 轻量档（JS） | `pev.pulse` | 首尾平滑淡入淡出脉冲叠加（零信任弹窗） |
| `BlackHole.event` | 原生档（C#） | `pev.black-hole` | 引力透镜装饰（`BlackHole.shader` + GPU/CPU 双路自包含） |
| `ColorGrading.event` | 原生档（C#） | `pev.color-grading` | 全屏调色 Pass + `.cube` LUT + 曲线/色轮自定义 IMGUI 面板 + Undo/Redo |
| `Video.event` | 原生档（C#） | `pev.video` | 装饰视频播放 + 裁剪/循环/末帧保持 + DSP 时钟与原曲静音仲裁 |
| `NoiseField.event` | 原生档（C#） | `pev.noise-field` + `pev.noise-field-state` | 独立多实例噪域 GPU 计算 + 标签状态切换 + 10→20 批量复制自愈 |

---

## 四、实机与自动化验收成绩（ADOFAI r150 + Unity 6000.3.25f1）

- **编译**：`PEV.Contracts`、`PEV.Core`（正式版 & 诊断版）、全部 4 个原生 `.event` 模块均为 **0 错误、0 警告**。
- **纯净度门禁 + 打包单测（`tools/test_v2_suite.py`）**：全部通过，`PURITY_HITS = 0`。
- **真实 ADOFAI r150 实机回归（`V2Harness`）**：**13 / 13 全部通过，0 失败，Unity `player.log` 零 PEV 异常与零 Shader 报错**：
  - `V2-BOOT-PURE`：`core=2.0.0 contract=2 builtinEvents=0`
  - `V2-TRUST-GATE-BLOCK`：3 个轻量档静默加载，4 个原生档被拦截为只读占位并生成 64 位 SHA-256 指纹
  - `V2-TRUST-GATE-APPROVE`：同意指纹后 8 个事件入口与 4 个原生模块全量就绪
  - `V2-DECORATION-PANEL-CLEAN`：无 `__pevUid`、默认空 `tag`、隐藏载体内部字段、原生装饰不受影响
  - `V2-DUPLICATE-10TO20`：真实多选 `DuplicateDecorations()` 10→20 零崩溃，`rows=20 uids=20 data=20 live=20 reopened=20/20`
  - `V2-UNDO-REDO-ATOMIC`：`init=0 set=2.25 undo=0 redo=2.25`
  - `V2-CAMERA-ARBITRATION`：`combined=(1.50,2.50) restored=0.0000`
  - `V2-CAMERAPASS-ISOLATION`：故障 Pass 2 自动熔断透传，Pass 1 与 Pass 3 正常渲染
  - `V2-AUDIO-DUCK-ARBITRATION`：`0.80 -> 0.40 -> 0.00 -> 0.40 -> 0.80` 精确合并与恢复
  - `V2-CONTROL-ARBITRATION`：优先级栈生效与按 Owner 精准回收
  - `V2-ALL7-LIVE-PLAY-AND-REWIND`：7 个事件包同谱播放与倒带零异常
  - `V2-UNLOAD-CLEAN`：切谱卸载后零残留模块、零残留身份、零残留 Pass
