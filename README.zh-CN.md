# ADOFAI Custom Events（`PEV.Core 3.0.0`）

[PEV Studio 事件工坊](studio/README.md) · 独立的游戏内可视化创建器与 Agent MCP 工具。

<p align="center">
  <a href="./README.md">English</a> |
  <strong>简体中文</strong> |
  <a href="./README.ja.md">日本語</a> |
  <a href="./README.ko.md">한국어</a>
</p>

**Programmable Events Core（`PEV.Core`）** 把独立 `.event` 接入《冰与火之舞》的编辑器和游玩流程。只装核心不增加具体事件。包决定图标、参数、编辑界面和行为，核心统一处理身份、保存、导出、生命周期与共享的宿主服务。

3.0.0 保留事件 v2，并提供 `PEV.Contracts.Objects`。脱离事件独立保存和运行的对象，可以通过另装的 UMM 模块登记，无需伪造事件或改核心。详见 [LTS 技术决议（历史）](./docs/LTS-DECISION.md) 和 [2.1 时期的本地验收记录](./docs/LTS-VERIFICATION.md)（历史，不是 3.0 验收）。

**状态（2027-01-02）：** 旧 `v3.0.0` Release 已撤回，`3.0.0` 保留给下一次真正满足 [翻译器契约](./docs/TRANSLATOR-CONTRACT.md) 的正式版。旧 [LTS-SPEC.md](./docs/LTS-SPEC.md) 与 [FINAL-LTS-VERDICT.md](./docs/FINAL-LTS-VERDICT.md) 仅为历史实现快照，不再是当前承诺；独立审计见 [THIRD-PARTY-AUDIT-2027-01-01.md](./docs/THIRD-PARTY-AUDIT-2027-01-01.md)。GitHub Latest 仍是历史 `lts-2.1.0`，其 Studio 带旧版默认启用的 `simulate_script`，不是受支持或安全推荐的版本。`v3.0.0-rc.1` 是历史预发布，**谱面不受支持（包括用它保存过的旧谱）**：请删除并重新添加受影响的事件。详见 [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md)。

**开发者语言：** 唯一的最高承诺是 [PEV 翻译器契约](./docs/TRANSLATOR-CONTRACT.md)：名字和语义只增不减，游戏更新只改背后的适配层。

---

## 核心理念

- **内核彻底零具体功能**：`PEV.Core` 不认识什么是噪域、视频、FFmpeg、全屏调色、LUT、曲线或黑洞；所有具体功能 100% 封装在各自的 `.event` 包内部。
- **原生优先寄生**：自定义可视化对象直接寄生为原版 `AddDecoration`（天然继承拖动、缩放、旋转、深度、`MoveDecorations`、多选、批量复制与 `Ctrl+Z` / `Ctrl+Y` 撤销重做）；自定义控制事件以原版安全格式寄生于轨道事件。
- **面板洁净、原生字段归还玩家**：四类对象都把唯一 `pev3:<base64url>` 令牌放在原生 `tag` 末尾；PEV 从标签输入框、装饰列表、`decorationTag`、`gameObject.name`、标签筛选和 `IParamSnapshot.Tag` 中彻底剥离它。PEV 宿主已不再强制隐藏 `decorationImage` 或 `maskingTarget`（探针 `shown_when_Mask=True`）；**但部分官方包仍通过 `hideNative` 隐藏原生字段**（BlackHole：`blendMode/maskingType/maskingTarget`；Video：`maskingType/maskingTarget/syncFloorDepth`；NoiseField：`blendMode`）——这与“完全归还玩家”的冲突已记入 [KNOWN-ISSUES.md](./docs/KNOWN-ISSUES.md)，仍需实现或主创明确豁免。旧 `pev2:` + `pev/<id>` 谱面只读兼容并在保存时自动迁移。
- **按谱加载**：从当前谱面目录读取 `.event`。外部文件要显式声明，导出时逐谱收集。缺包时保留只读数据。
- **双档 `.event` 架构**：
  - **轻量档（`JSON + JS`）**：零编译、仅几 KB，在受限 Jint 沙箱内静默运行，零信任弹窗。
  - **原生档（内嵌受管 C# `.dll`）**：新指纹须先获本机授权；拒绝则保留只读占位。批准的代码与游戏同进程执行。**注意：当前信任是本机 SHA-256 指纹白名单（TOFU），不是作者签名，也不覆盖 scripts/素材/入口声明**；详见 [SECURITY.md](./SECURITY.md) 与独立审计。

---

## 七大正交物理接触面（`PEV.Contracts`）

`PEV.Contracts.dll` 不依赖 Harmony、Jint 或 `Assembly-CSharp`。下列七组是事件接口，平级对象登记另见 [ObjectContracts.cs](./src/PEV.Contracts/Objects/ObjectContracts.cs)：

1. **持久化与身份面**（`PEV.Contracts.Storage`）：动作仍用 `EditorComment(@PEV2)`，四类对象统一使用 `pev3:` 标签载体、全局唯一 UID、旧 `pev2:` 自动迁移与不可变深拷贝快照。
2. **包、资产与信任网关面**（`PEV.Contracts.Packages`）：谱面目录隔离扫描、包内虚拟文件系统、Mono 按 `(packageId, sha256)` 缓存程序集、SHA-256 信任确认与异常熔断。
3. **编辑器、自定义控件插槽与 Undo/Redo 事务面**（`PEV.Contracts.Editor`）：原生面板裁剪与字段注入、`IInspectorWidget` 自定义控件插槽、原生 `Ctrl+Z` / `Ctrl+Y` 原子事务。
4. **时间轴与确定性状态机面**（`PEV.Contracts.Lifecycle`）：编译期、开局、到格触发、帧更新/后更新、暂停恢复、确定性倒带与销毁回收。
5. **游戏领域桥接面**（`PEV.Contracts.Game`）：轨道几何、BPM 与节拍时钟、星球、游玩统计、装饰查询、输入、实时信号订阅与编译期原生事件注入。
6. **视听与叠加输出面**（`PEV.Contracts.Output`）：装饰视觉句柄、通用相机后处理 Pass、`scrConductor` 同步音频/DSP 与 FFT 频谱、通用叠加画布。
7. **执行与多事件冲突仲裁面**（`PEV.Contracts.Arbitration`）：可合成相机增量通道、有序异常隔离后处理链、原曲压低/静音作用域合并、优先级控制覆写栈与轻量档 JS 沙箱（`pev.*`）。

---

## 官方 `.event` 事件包

本次构建在 `dist/release-3.0.0/` 产出核心 ZIP、Studio ZIP、七个事件包与 `SHA256SUMS.txt`，事件包与核心分开存放。旧谱应保留原版包和内容指纹。[开发指南](./docs/EVENT-DEVELOPMENT-GUIDE.md)说明旧调色包的外部素材如何补交。

| 事件包 | 档位 | 说明 |
|---|---|---|
| `CameraWarp.event` | 轻量档（JS） | 原生缓动前景闪光 + 可合成相机震动 |
| `ScreenShake.event` | 轻量档（JS） | 支持目标格解析与跨变速 BPM 计时的衰减震动 |
| `Pulse.event` | 轻量档（JS） | 首尾平滑淡入淡出的呼吸脉冲叠加效果 |
| `BlackHole.event` | 原生档（C#） | 按原生深度分层的引力透镜装饰（GPU 计算 + CPU 兜底） |
| `ColorGrading.event` | 原生档（C#） | 专业全屏调色：四向色轮、主/RGB/色相曲线、8 段 HSL、`.cube` LUT、实时示波器与时间轴交叉淡化 |
| `Video.event` | 原生档（C#） | 装饰视频播放：完整/填满裁切/拉伸缩放、裁剪循环、保持末帧、DSP 同步与 FFmpeg 自动转码缓存 |
| `NoiseField.event` | 原生档（C#） | 多深度 GPU 噪域（`pev.noise-field` + 伴生 `pev.noise-field-state`）：海岸线、发光外扩、自定义着色与星球触点涟漪 |

---

## 安装与使用

1. 为《冰与火之舞》安装 [Unity Mod Manager（UMM）](https://www.nexusmods.com/site/mods/21)。
2. 将一份**全新本地构建**产生的 `dist/release-3.0.0/PEV.Core-3.0.0.zip` 拖入 UMM 的 **Mods** 标签页。`v3.0.0` 正式版尚未发布，请勿使用旧缓存或已撤回的 3.0.0 压缩包。已上线版本见 [GitHub Releases](https://github.com/ShakeCrane/ADOFAI-Custom-Events/releases)。
3. 将谱面所需的 `.event` 文件放到 `level.adofai` 同级目录下，用编辑器打开谱面即可。
4. 轻量档 `.event` 直接静默加载；首次遇到新的原生档 `.event` 时，核对事件名与 SHA-256 指纹并同意一次即可永久放行。

---

## 仓库目录结构

```text
src/
├── PEV.Contracts/        # Event v2 + Object v1 (PEV.Contracts.dll)
├── PEV.Core/             # 零具体功能的纯净微内核（PEV.Core.dll）
├── PEV.EventSDK/         # 内核外可选开源辅助库（供 .event 作者按需编入）
├── Events/               # 全部 7 个官方自包含 .event 源码
└── UnityShaders/         # HLSL / Compute / Unity 着色器源码
template-events/          # 开箱即用的已打包 2.0 .event 事件包
tools/                    # 打包器、发布构建器、纯净度测试与 Shader Bundle 构建工具
docs/                     # 架构基线报告、2.0 开发指南与第三方许可声明
```

---

## 从源码构建与测试

环境要求：.NET SDK（`net48`）、Python 3.11+、Node.js 22.18+ 与 npm、本地已安装 UMM 0.33.0.0（实测版本）的 ADOFAI r152。

```powershell
# 1. 还原 Jint / Acornima 依赖
python tools/restore_dependencies.py

# 2. 安装 Studio 构建/测试依赖（每个检出一次）
cd studio
npm ci
cd ..

# 3. 在全新目录中构建 Core + Studio + 七个 .event 包 + SHA256SUMS.txt
python tools/build_release.py --game-dir "D:\Program Files (x86)\Steam\steamapps\common\A Dance of Fire and Ice"

# 4. 运行纯净度门禁（核心/契约零业务词）与事件包校验测试
python tools/test_v2_suite.py
```

`build_release.py` 先在暂存目录构建，并校验 Studio ZIP 内嵌的是刚构建出的七个包；若 `--out` 目录非空会拒绝构建，避免新旧混装。请换新路径，或显式加 `--replace` 整体重建。改动事件包后，先用 `--sync-templates` 重建并提交更新后的 `template-events/`，再从干净检出发布。

---

## 文档与许可

- [2.1 时期历史验收记录（非 3.0 验收）](./docs/LTS-VERIFICATION.md) · [2.0 历史验收记录](./docs/CORE-BASELINE.md)
- [PEV 2.0 `.event` 开发指南](./docs/EVENT-DEVELOPMENT-GUIDE.md)
- [AI 与 MCP 通用事件规范（单一真值）](./docs/AI-EVENT-SPEC.md) · [llms.txt](./llms.txt)
- [PEV Studio · 事件工坊与 MCP 接入](./studio/README.md)
- [第三方组件许可](./docs/third-party/README.md)
- 开源协议：[LICENSE](./LICENSE)
