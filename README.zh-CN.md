<p align="center">
  <img src="./docs/assets/readme-banner.svg" alt="PEV — A Dance of Fire and Ice 可编程事件" width="100%"/>
</p>

<p align="center">
  <a href="./README.md">English</a> ·
  <strong>简体中文</strong> ·
  <a href="./README.ja.md">日本語</a> ·
  <a href="./README.ko.md">한국어</a>
</p>

<p align="center">
  <em>Programmable Events Core —— 让 ADOFAI 事件像原生一样自然、干净、随谱而行。</em>
</p>

> [!IMPORTANT]
> **状态：3.0.0 候选版——尚未发布，不是 LTS。** 旧 `v3.0.0` Release 已撤回，`3.0.0` 保留给下一次真正满足 [翻译器契约](./docs/TRANSLATOR-CONTRACT.md) 的正式版。GitHub Latest 仍是历史 `lts-2.1.0`，其 Studio 带旧版默认启用的 `simulate_script`；`v3.0.0-rc.1` 也是历史预发布，**整体不受支持——用它保存过的谱面须删除并重加受影响的事件**。详见 [Known Issues](./docs/KNOWN-ISSUES.md) 与 [当前实机证据](./docs/evidence/2027-01-02-current/README.md)。

## 让 Agent 帮你做事件

把下面这段提示词复制给任意有能力的 Agent。它只负责安装并调用仓库内的 **`pev-event-creator`** skill，后续的 grilling 访谈与制作流程全部由 skill 指导；技术细节藏在 skill 里面。

```text
请把本仓库 `skills/pev-event-creator/` 里的 `pev-event-creator` skill 安装到你的技能目录，然后按该 skill 的 grilling 模式访谈我的需求，帮我制作一个 PEV 的 ADOFAI 自定义事件。用中文交流；在我确认设计之前不要写代码或构建。
```

该 skill 也随 Studio 分发在 `PEV.Studio/skills/pev-event-creator/`，安装说明见 [Skill 与安装](./skills/README.md)。更喜欢可视化编辑？直接打开 [PEV Studio](./studio/README.md)。

## 快速开始

**玩家**
1. 为《冰与火之舞》安装 Unity Mod Manager。
2. 通过 UMM 的 **Mods** 页安装本地构建的 `PEV.Core-3.0.0.zip`。不要使用缓存/已撤回的 3.0.0 归档，也不要使用公开的旧 Latest/rc.1。
3. 把谱面所需的 `.event` 放到 `level.adofai` 同目录。脚本事件立即运行；原生事件首次出现时需批准一次 SHA-256 指纹。

**构建者** — 需要 .NET SDK（net48）、Python 3.11+、Node.js 22.18+ 与 npm、ADOFAI r152 + UMM 0.33.0.0。

```powershell
python tools/restore_dependencies.py
cd studio; npm ci; cd ..
python tools/build_release.py --game-dir "<你的 ADOFAI 安装目录>"
python tools/test_v2_suite.py
```

发布入口在干净源码树上把 Core ZIP、Studio ZIP、七个官方 `.event` 与 `SHA256SUMS.txt` 构建到 `dist/release-3.0.0/`。更多步骤见下方 [工具箱与文档](#工具箱与文档)。

## PEV 如何拼在一起

<p align="center">
  <img src="./docs/assets/readme-flow.svg" alt="PEV 架构：Studio 与随谱分发的 .event 输入 PEV.Core，PEV.Host.ADOFAI 适配原生游戏" width="100%"/>
</p>

- **内核精简、不绑具体功能** —— 只管无损存储、UID、加载、信任隔离、生命周期与最小仲裁；噪域、视频、调色、黑洞等全部在各自 `.event` 中，`PEV.Core` 不硬编码任何特效业务。
- **原生优先** —— 动作事件寄生于原生轨道事件；装饰事件附着在原生 `AddDecoration` / `AddParticle` / `AddText` / `AddObject` 行上，拖动、变换、深度、复制、撤销/重做与导出由游戏原生能力提供。（当前实机证据覆盖 `AddDecoration` 行；其余三族的元数据注入另行测试——详见 KNOWN-ISSUES。）
- **对玩家干净** —— 单个 `pev3:` 载体令牌藏在原生 `tag` 末尾，并从输入框、列表、对象名和标签中剥离；缺包保留为只读、无损占位记录。
- **稳定的开发者语言** —— [翻译器契约](./docs/TRANSLATOR-CONTRACT.md) 只增不改；游戏相关适配集中在 `PEV.Host.ADOFAI`。
- **双档运行** —— 大多数效果用 `script`（Jint JS、零信任弹窗）；确需 GPU、音频、编辑器或原生对象能力时用 `native` / `hybrid` C#。
- **已知承诺冲突（如实披露）** —— PEV 宿主已不再强制隐藏 `decorationImage`/`maskingTarget`，但部分官方 manifest 仍通过 `hideNative` 隐藏原生字段（BlackHole：`blendMode/maskingType/maskingTarget`；Video：`maskingType/maskingTarget/syncFloorDepth`；NoiseField：`blendMode`）。这需要实现或主创明确豁免，详见 [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md)。

## 官方事件包

| 事件包 | 档位 | 展示什么 |
|---|---|---|
| `CameraWarp.event` | 轻量 · JS | 原生缓动镜头运动与闪光 |
| `ScreenShake.event` | 轻量 · JS | 感知目标砖 BPM 的镜头震动 |
| `Pulse.event` | 轻量 · JS | 生命周期有界的平滑脉冲叠加层 |
| `BlackHole.event` | 原生 · C# | 感知深度的引力透镜装饰 |
| `ColorGrading.event` | 原生 · C# | 全屏调色：曲线、LUT、示波器、编辑器控件 |
| `Video.event` | 原生 · C# | 装饰承载的视频平面、导出与 FFmpeg 缓存 |
| `NoiseField.event` | 原生 · C# | 多深度 GPU 噪域 + 配套状态动作 |

七个包都是自包含 `.event`；升级时请固定保留旧谱正在使用的包。更多混合示例见 [Studio Showcase](./studio/SHOWCASE.md)。

## 工具箱与文档

| 从这里开始 | 用途 |
|---|---|
| [翻译器契约](./docs/TRANSLATOR-CONTRACT.md) | 名称、语义与只增不改的唯一最高承诺。 |
| [AI 与 MCP 事件规范](./docs/AI-EVENT-SPEC.md) · [llms.txt](./llms.txt) | 完整 manifest、`pev.*` 脚本 API、原生 `PEV.Contracts`、MCP 工作流与示例。 |
| [PEV Studio 与 MCP](./studio/README.md) | 可视化事件工坊、内置模板、MCP 服务器与原生构建。 |
| [Agent Skill：pev-event-creator](./skills/pev-event-creator/SKILL.md) | 可安装的 grilling 优先工作流；技术参考随 skill 一起分发。 |
| [文档治理](./docs/DOCUMENTATION-GOVERNANCE.md) | MCP/文档四语同步与审查清单。 |
| [Known Issues](./docs/KNOWN-ISSUES.md) | 如实状态、残余阻断与候选门禁。 |
| [当前证据](./docs/evidence/2027-01-02-current/README.md) | 候选哈希、实机兼容/噪域探针报告与证据边界。 |
| [事件开发指南](./docs/EVENT-DEVELOPMENT-GUIDE.md) · [Studio README](./studio/README.md) | 上手创作与打包细节。 |
| [安全](./SECURITY.md) · [第三方声明](./docs/third-party/README.md) · [许可证](./LICENSE) | 信任模型、限制、署名与 AGPLv3 项目许可。 |

### 构建与测试说明

- `build_release.py` 全流程暂存并校验：清理被忽略构建产物、从 lockfile 重装 Studio 依赖、校验 `docs/third-party` 通知白名单、内嵌模板/AI 规范/枚举目录；只有干净源码树才打印 `RELEASE DIR READY`，脏树/`--allow-dirty` 会标记为非发布候选。
- `python tools/test_v2_suite.py` 需要先构建事件 runtime DLL。Core 测试需从仓库根目录运行；Studio 用 `npm test`（原生构建测试需设置 `ADOFAI_GAME_DIR`）。
- 本仓库是处于持续审计中的候选版。把任何绿灯当作发布证明之前，请先读 [Known Issues](./docs/KNOWN-ISSUES.md)。

<p align="center"><sub>PEV · Programmable Events for A Dance of Fire and Ice · Contract 1 · ABI v2 · 3.0.0 候选</sub></p>
