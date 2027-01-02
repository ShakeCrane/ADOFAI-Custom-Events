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
> **状态：v3.0.0 LTS——已于 2027-01-02 正式发布。** 正式版包含 `PEV.Core-3.0.0.zip`（Core + Host）、`PEV.Studio-3.0.0.zip`、7 个官方 `.event` 包与 `SHA256SUMS.txt`；校验和、构建报告与实机证据见 [v3.0.0 LTS 发布证据](./docs/evidence/2027-01-02-v3.0.0-release/README.md)。旧 GitHub Releases 已全部下架：`lts-2.1.0` 等旧版本仅作为历史 git tag 保留，没有任何可执行的 Release；`v3.0.0-rc.1` 的 Release 与 tag 已删除。`v3.0.0` 是唯一的 Latest。`v3.0.0-rc.1` 是历史预发布，**整体不受支持**：用它保存过且含官方事件行的谱面，必须删除并重加受影响事件或进行迁移。LTS 只承诺 Contract 1 内的事件，以及 2.0/2.1 旧包与旧谱的兼容，不包含 rc.1。维护以冻结规范为核心：Contract/ABI、`pev.*`、manifest/storage、官方事件公开面与 MCP 公共面只增不减；Core/Host 内部实现不冻结，下一次 ADOFAI/Unity 更新若需适配，将维护 Host/Core 适配。不承诺固定日历 SLA 或 EOL 日期。详见 [支持环境](./docs/SUPPORTED.md) 与 [Known Issues](./docs/KNOWN-ISSUES.md)。

## 让 Agent 帮你做事件

把下面这段提示词复制给任意有能力的 Agent。它只负责安装并调用仓库内的 **`pev-event-creator`** skill，后续的 grilling 访谈与制作流程全部由 skill 指导；技术细节藏在 skill 里面。

```text
请把本仓库 `skills/pev-event-creator/` 里的 `pev-event-creator` skill 安装到你的技能目录，然后按该 skill 的 grilling 模式访谈我的需求，帮我制作一个 PEV 的 ADOFAI 自定义事件。用中文交流；在我确认设计之前不要写代码或构建。
```

该 skill 也随 Studio 分发在 `PEV.Studio/skills/pev-event-creator/`，安装说明见 [Skill 与安装](./skills/README.md)。更喜欢可视化编辑？直接打开 [PEV Studio](./studio/README.md)。

## 快速开始

**玩家**
1. 为《冰与火之舞》安装 Unity Mod Manager。
2. 从 v3.0.0 LTS Release 下载 `PEV.Core-3.0.0.zip`（需要工坊时再下载 `PEV.Studio-3.0.0.zip`），并对照 Release 的 `SHA256SUMS.txt` 校验每个文件。通过 UMM 的 **Mods** 页安装 `PEV.Core-3.0.0.zip`——它同时包含 Core 与 Host。不要使用已撤回的 3.0.0 构建、`lts-2.1.0` 或 `rc.1` 的缓存、镜像或第三方副本。
3. 把谱面所需的正式版 `.event` 放到 `level.adofai` 同目录（Release 内含 7 个官方包并附校验和）。脚本事件立即运行；原生事件首次出现时需批准一次覆盖 `runtime/**/*.dll` 的 SHA-256 指纹。

**构建者** — 需要 .NET SDK（net48）、Python 3.11+、Node.js 22.18+ 与 npm、ADOFAI r152 + UMM 0.33.0.0。

```powershell
python tools/restore_dependencies.py
cd studio; npm ci; cd ..
python tools/build_release.py --game-dir "<你的 ADOFAI 安装目录>"
python tools/test_v2_suite.py
```

发布入口在干净源码树上把 Core ZIP、Studio ZIP、七个官方 `.event` 与 `SHA256SUMS.txt` 构建到 `dist/release-3.0.0/`。`docs/host-enums.json` 不再提交、也不再随任何包分发：`build_release.py --game-dir` 会用你本机的合法安装生成临时目录到仓库外；Studio 校验与打包使用显式配置的本地目录（`PEV_HOST_ENUMS_PATH`，`pack_event.py` 与 Studio 构建自检用 `--host-enums`）。`PEV.Studio-3.0.0.zip` 随包提供零游戏数据的本地生成器源码（`PEV.Studio/tools/HostEnumCatalog/`），仅下载 Studio ZIP 的用户无需克隆仓库即可在本机生成目录。没有目录时，仅含 `Enum:` 的校验 fail-closed，非 Enum 校验照常进行。详见 [宿主枚举目录](./docs/HOST-ENUM-CATALOG.md)。

## PEV 如何拼在一起

<p align="center">
  <img src="./docs/assets/readme-flow.svg" alt="PEV 架构：Studio 与随谱分发的 .event 输入 PEV.Core，PEV.Host.ADOFAI 适配原生游戏" width="100%"/>
</p>

- **内核精简、不绑具体功能** —— 只管无损存储、UID、加载、信任隔离、生命周期与最小仲裁；噪域、视频、调色、黑洞等全部在各自 `.event` 中，`PEV.Core` 不硬编码任何特效业务。
- **原生优先** —— 动作事件寄生于原生轨道事件；装饰事件附着在原生 `AddDecoration` / `AddParticle` / `AddText` / `AddObject` 行上，拖动、变换、深度、复制、撤销/重做与导出由游戏原生能力提供。（v3.0.0 实机证据覆盖全部四类原生家族：AddText/AddParticle/AddObject 通过合成原生家族探针夹具验证真实落行、Inspector 面板、撤销/重做与保存重开导出；七个官方包仍使用 `AddDecoration`/动作载体。确切范围见 KNOWN-ISSUES。）
- **对玩家干净** —— 单个 `pev3:` 载体令牌藏在原生 `tag` 末尾，并从输入框、列表、对象名和标签中剥离；缺包保留为只读、无损占位记录。
- **稳定的开发者语言** —— [翻译器契约](./docs/TRANSLATOR-CONTRACT.md) 只增不改；游戏相关适配集中在 `PEV.Host.ADOFAI`，Core/Host 内部实现不冻结。
- **双档运行** —— 大多数效果用 `script`（Jint JS、零信任弹窗）；确需 GPU、音频、编辑器或原生对象能力时用 `native` / `hybrid` C#。
- **已知边界（如实披露）** —— PEV 宿主已不再对普通载体强制隐藏 `decorationImage`/`maskingTarget`，但三个官方 manifest 有意用 `hideNative` 隐藏其自定义渲染器未实现的原生语义：BlackHole 隐藏 `blendMode/maskingType/maskingTarget`；Video 隐藏 `maskingType/maskingTarget/syncFloorDepth`；NoiseField 隐藏 `blendMode`。这是 v3.0.0 LTS 的显式规范边界，不得宣称所有原生字段已归还。详见 [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md)。

## 安全与资源边界

- **没有脚本模拟** —— `simulate_script` 不属于 v3.0.0 LTS：MCP 服务器永不执行包 JavaScript，Studio/MCP 工具面不提供任何 Node `vm` 脚本模拟工具，历史上的 `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION` 逃生口不会启用任何能力。`validate` 是静态检查；`simulate_graph` 只做图节点数值预览。运行时脚本行为与真实 Jint 帧耗时必须以游戏内试放验证。
- **窄信任** —— TrustGate 只对 `runtime/**/*.dll` 字节集合做首次信任 SHA-256 TOFU，不覆盖脚本、素材、manifest 入口声明、作者或整个包。撤销在下一次加载/重启后彻底生效；运行中已加载的程序集不能卸载。原生 `.event` 被信任后在进程内以用户权限运行。
- **资源上限** —— 脚本：聚合内存 256 MiB（每引擎 32 MiB，至多 8 个并发引擎）、聚合 CPU 每 5000 ms 滚动窗口 2000 ms。ColorGrading：LUT 单文件 16 MiB，缓存 8 条/12 MiB 估算，每模块活跃层 8。Video：FFmpeg 全局并发 2、队列 16、等待 60 s；缓存 64 条/256 MiB；单面 RT ≤ 8,294,400 像素，全局 8 RT/128 MiB 估算，每会话 16 表面；只使用从系统 PATH 可信绝对路径解析到的 `ffmpeg`。NoiseField：全局 12 层、估算 256 MiB RT 预算。完整限制、机制与残余风险见 [SECURITY.md](./SECURITY.md) 与 [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md)。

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

七个包都是自包含 `.event`，合计 8 个事件（`NoiseField.event` 含一个装饰与一个状态动作）。升级时请固定保留旧谱正在使用的包。更多混合示例见 [Studio Showcase](./studio/SHOWCASE.md)。

## 工具箱与文档

| 从这里开始 | 用途 |
|---|---|
| [翻译器契约](./docs/TRANSLATOR-CONTRACT.md) | 名称、语义与只增不改的唯一最高承诺。 |
| [AI 与 MCP 事件规范](./docs/AI-EVENT-SPEC.md) · [llms.txt](./llms.txt) | 完整 manifest、`pev.*` 脚本 API、原生 `PEV.Contracts`、MCP 工作流与示例。 |
| [PEV Studio 与 MCP](./studio/README.md) | 可视化事件工坊、内置模板、MCP 服务器与原生构建。 |
| [Agent Skill：pev-event-creator](./skills/pev-event-creator/SKILL.md) | 可安装的 grilling 优先工作流；技术参考随 skill 一起分发。 |
| [文档治理](./docs/DOCUMENTATION-GOVERNANCE.md) | MCP/文档四语同步与审查清单。 |
| [支持环境](./docs/SUPPORTED.md) | v3.0.0 LTS 支持矩阵、维护承诺与兼容范围。 |
| [Known Issues](./docs/KNOWN-ISSUES.md) | v3.0.0 LTS 当前已知限制、维护边界、残余风险与证据边界。 |
| [v3.0.0 LTS 发布证据](./docs/evidence/2027-01-02-v3.0.0-release/README.md) | 发布校验和、实机兼容/噪域探针报告与证据边界。 |
| [事件开发指南](./docs/EVENT-DEVELOPMENT-GUIDE.md) · [Studio README](./studio/README.md) | 上手创作与打包细节。 |
| [安全](./SECURITY.md) · [第三方声明](./docs/third-party/README.md) · [许可证](./LICENSE) | 信任模型、限制、署名与 AGPLv3 项目许可。 |

### 构建与测试说明

- `build_release.py` 全流程暂存并校验：清理被忽略构建产物、从 lockfile 重装 Studio 依赖、校验 `docs/third-party` 通知白名单、内嵌模板/AI 规范/skill，并拒绝任何随包或嵌入的宿主枚举目录；只有干净源码树才打印 `RELEASE DIR READY`，脏树/`--allow-dirty` 会标记为非发布候选。
- `python tools/test_v2_suite.py` 需要先构建事件 runtime DLL。Core 测试需从仓库根目录运行；Studio 用 `npm test`（原生构建测试需设置 `ADOFAI_GAME_DIR`）。
- v3.0.0 LTS 本机发布门禁：Core **131**、Python **23**、NoiseField mask **10**、Studio 无游戏 **75 pass / 2 skip**、带 `ADOFAI_GAME_DIR` **77 pass**；Contracts v2 **497** / v3 **621**、Host **683** Contract-1 项（按 §2.1 排除 34 项 `[Assembly-CSharp]` 逃生口）、JS **21 signatures + 9 callbacks**、MCP **15 tools / 2 prompts / 6 resources**、官方事件 **7 包 / 8 事件**、manifest **187 frozen vectors**（未配置本地枚举目录时跳过 5 个依赖枚举成员的样例）、storage **76 golden vectors**、legacy 指纹台账 **37 条真实资产**。
- GitHub Actions 只跑 Studio 测试/MCP 表面检查，以及无游戏安装的静态/规范检查（脚本 API、官方事件、manifest/storage 契约及其工具测试）；不跑 Core 131、Python 23、mask 10、发布构建或实机。CI 绿灯不是实机证据；已知证据边界见 [Known Issues](./docs/KNOWN-ISSUES.md)。

<p align="center"><sub>PEV · Programmable Events for A Dance of Fire and Ice · Contract 1 · ABI v2 · v3.0.0 LTS（2027-01-02）</sub></p>
