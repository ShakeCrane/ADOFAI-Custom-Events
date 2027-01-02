# PEV Studio · 事件工坊（v3.0.0 LTS）

独立的 Unity Mod Manager 模组。进入 ADOFAI 关卡编辑器，按 **F8** 打开或收起。工坊编辑 .event 包；选砖、事件实例、轨道、音频、播放和撤销谱面操作由 ADOFAI 与 PEV.Core 处理。游戏外只有工程工具与 MCP，没有另一个播放器。

## 安装

1. Windows 上安装 Unity Mod Manager、启用 PEV.Core 3.0.0（**v3.0.0 LTS 正式版**，来自 v3.0.0 Release 的 `PEV.Core-3.0.0.zip`；不要使用已撤回的旧构建、`lts-2.1.0` 或 rc.1）。确保游戏启动时 PATH 可找到 Node.js 22.18+（node）和 Python 3.11+（python）；安装后重启 Steam 使其读取新环境。编译 C# 另需 .NET SDK 和 net48 引用程序集。
2. 退出游戏，从 v3.0.0 LTS Release 下载 **`PEV.Studio-3.0.0.zip`** 并对照 Release 的 `SHA256SUMS.txt` 校验，然后解压到游戏的 Mods（单独从源码构建时为 `studio/dist/PEV.Studio.zip`，ZIP 内根目录均为 `PEV.Studio/`）。确认 Mods/PEV.Studio/Info.json 存在。启动游戏，在 UMM 启用 PEV Studio。无需 npm install 或启动网页。
3. 打开一张已保存的测试谱面，选一块地板。按 F8 → 新建工程 → 填工程名与唯一包 ID。脉冲、镜头震动、音频频谱、空白事件可直接用图编辑；[全功能示范](SHOWCASE.md) 是带原生源码的混合包。也可填写 .event 的本地绝对路径导入新副本。

## 本地宿主枚举目录（`Enum:` 校验）

`docs/host-enums.json` 已从当前仓库树删除，也不再随 Studio ZIP/bundle 或任何事件包分发。`PEV.Studio-3.0.0.zip` 随包提供零游戏数据的本地生成器源码（`PEV.Studio/tools/HostEnumCatalog/`），仅下载 Studio ZIP 的用户无需克隆仓库即可在本机合法 ADOFAI r152 安装上生成目录到仓库外/包外路径（例如 `dotnet run --project "<PEV.Studio>\tools\HostEnumCatalog\HostEnumCatalog.csproj" -c Release -- "<ADOFAI>\A Dance of Fire and Ice_Data\Managed" "$env:LOCALAPPDATA\PEV\host-enums-r152.json"`），再显式提供：

- Studio/MCP 进程：设置环境变量 `PEV_HOST_ENUMS_PATH` 指向该 JSON 后重启游戏或 MCP 进程；MCP `validate` 与 Studio `validate` 读取它。
- 命令行打包：`python tools/pack_event.py --host-enums <path> ...`。
- 源码构建 Studio 自检：在 `studio/` 下 `node build.mjs --host-enums <path>`（不读取、不嵌入、不复制进任何 bundle/ZIP）。

没有显式目录时，**仅含 `Enum:` 的校验 fail-closed**（报不可验证），非 Enum 校验照常工作；公共 CI 只使用合成 fixture。历史上该元数据曾随公开树/Studio ZIP 分发，相关副本的许可风险与现行生成方式见 [HOST-ENUM-CATALOG.md](../docs/HOST-ENUM-CATALOG.md)。

## 创作与试放

- 在参数面板维护字段，在行为图编辑节点和连线。切换事件、标签或同步前先保存各页草稿。工程撤销/重做只处理已保存的工程修订。
- 源码页可查看已保存的图生成的 JS，或确认后转换成手写脚本。可编辑 JS、C#、Shader 等文本，按包内相对路径添加二进制素材。清单页直接编辑 schema 2 JSON。导入只读取文件，不执行脚本，不反编译程序集或重建图。
- 构建与试放 → 检查诊断 → 打包现有文件，首次构建全功能示范或改过 C# 时选 **编译 C# 并打包**。只对已审查的可信源码执行编译。临时工程隔离编译输入，dotnet 仍以当前用户权限运行。导入、编译和在 Core 中批准 DLL 是三个独立操作。打包复用仓库 tools/pack_event.py；生成的 .event 不含工程历史和节点布局，保留工程才能继续编辑行为图。
- 先保存测试谱。**安装到当前谱面会写入谱面目录并重开谱面，游戏的撤销历史会清空。** 按提示操作，需要时按 F8 收起工坊，在 Core 中确认原生包指纹。选中一块允许放置的地板，回工坊点「插入至所选地板」，再按 F8 用游戏原生播放。谱面保存由用户控制。工坊不会代替用户批准任何程序集。

默认工程目录为用户主目录下 PEV-Studio，可用启动前的环境变量 PEV_STUDIO_HOME 改为绝对路径。每个工程有 project.pevproj、files/、.studio/ 历史，产物在 dist/<工程名>.event。备份时复制整个工程。服务通过私有管道通信，首次打开工坊时启动。

## MCP（stdio）

将以下路径改为解压后的实际位置。游戏和 MCP 使用相同用户或设置相同 PEV_STUDIO_HOME；如需由 Agent 编译 C#，为 MCP 进程设置 ADOFAI_GAME_DIR 为游戏根目录。若工程使用 `Enum:` 参数，再为 MCP 进程设置 `PEV_HOST_ENUMS_PATH` 指向你本机生成的本地枚举目录。

~~~json
{
  "mcpServers": {
    "pev-studio": {
      "command": "node",
      "args": ["D:/Games/ADOFAI/Mods/PEV.Studio/studio/server/mcp.mjs"]
    }
  }
}
~~~

从源码开发可在 studio 目录直接运行 `node --import tsx server/mcp.ts`。连接后建议按以下流程使用：

> **Agent skill（grilling 优先）**：Studio ZIP 与仓库都随附 `skills/pev-event-creator/`。先让 Agent 按 [INSTALL.md](../skills/pev-event-creator/INSTALL.md) 安装，再读取 `SKILL.md`；它会先逐项访谈需求、复述并确认，再通过本 MCP 的 revision/dryRun/validate/build 流程制作与本地化（en / zh-CN / ja / ko）。MCP `instructions` 与 `get_capabilities` 也会指向该 skill 和 grilling 协议。四语 README 中的“复制给 Agent”提示词只是安装/调用入口，技术细节均在 skill 内。

1. **能力与规范发现**：先调用 `get_capabilities` 获取 PEV.Core 3.0.0 LTS 的全部 14 项能力、10 个控制键、白名单原生事件、14 种参数类型、沙箱预算、意图决策矩阵与 7 个官方示例索引；按需调用 `get_reference(topic)`（支持 `overview` / `manifest` / `script-api` / `native-contracts` / `studio-workflow` / `cookbook`）或直接读取 MCP Resources（`pev://spec/<topic>`）。内置 MCP Prompts `design_event` 与 `audit_event` 可直接引导 Agent 先与用户对齐意图再动手创作或逐项审查。MCP 公共面为 **15 个工具 / 2 个提示词 / 6 个资源**。离线 AI 参考（含冻结版 Contracts 声明）同步打包在 `AI-EVENT-SPEC.md`（仓库位于 [docs/AI-EVENT-SPEC.md](../docs/AI-EVENT-SPEC.md)，索引见 [llms.txt](../llms.txt)）。
2. **创建或导入工程**：调用 `list_projects`、`create_project`（传 `name`、`packageId`、`template`：`pulse` / `shake` / `spectrum` / `blank` / `showcase`），或 `import_package`（传 `name` 和 `example` 或 `base64`）。`open_project` 返回工程与 `revision`。

用 apply_changes 预览一组操作，例如：

~~~json
{
  "name": "雾中",
  "revision": "替换为 open_project 返回值",
  "dryRun": true,
  "changes": [
    {"op":"parameter","id":"studio.mist","name":"duration","fields":{"default":2}}
  ]
}
~~~

确认差异后改为 dryRun: false。写入、undo、redo、add_asset、build 必须携带当前 revision，冲突时重新读取并合并。游戏里点「重新载入 / 同步 MCP」。read_source、compile_graph、simulate_graph、validate 分别用于读取源码、查看图生成的 JS、图节点在单次触发后的数值预览（不加载谱面、不执行脚本）以及零执行静态检查工程（含 `pev.*` 接口与原生动作白名单检查）。**LTS Studio/MCP 不提供 `simulate_script`：MCP 永不执行包 JavaScript；没有 Node vm 脚本模拟工具，也没有 `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION` 逃生口（该历史环境变量不会启用任何能力）。** 运行时脚本行为与 Jint 帧耗时必须以游戏内试放为准。`validate` 对 `Enum:` 的校验需要显式配置本地宿主枚举目录（见上）；没有目录时仅含 `Enum:` 的校验 fail-closed，非 Enum 校验照常。build 的 buildNative 默认关闭，只对已审查的可信源码启用；外部 MCP 进程编译原生代码时，须在该进程环境中设置 ADOFAI_GAME_DIR 指向安装了 Core 的游戏根目录。离线静态校验与图数值预览能提前拦截接口误用，但最终实机表现与 Jint 帧耗时仍应以游戏内试放为准。MCP 不能直接改动正在编辑的谱面。

## 安全与资源边界

- **脚本模拟已移除**：Studio 生产路径与 MCP 工具面没有 `simulate_script`，MCP 永不执行包 JS，不存在 Node vm 脚本模拟工具或任何开关/环境变量；仓库内仅供自动化测试的 `studio/server/simulate.ts` 不注册为工具、不被 Studio 生产路径调用。`validate` 是静态检查，`simulate_graph` 只是图节点数值预览。
- **信任**：TrustGate 只对 `runtime/**/*.dll` 集合做首次信任 SHA-256 TOFU，不覆盖脚本、素材、manifest 入口声明、作者或整个包；撤销在下一次加载/重启后彻底生效，运行中已加载程序集不能卸载；被信任的原生代码在进程内以用户权限运行。导入、编译、Core 批准是三个独立操作。
- **资源上限**：脚本聚合内存 256 MiB（32 MiB/引擎，至多 8 并发引擎）、聚合 CPU 2000 ms/5000 ms 滚动窗口；ColorGrading LUT 单文件 16 MiB、缓存 8 条/12 MiB、每模块活跃层 8；Video FFmpeg 全局并发 2/队列 16/等待 60 s、缓存 64 条/256 MiB、RT 单面 ≤ 8,294,400 像素、全局 8 RT/128 MiB、每会话 16 表面，仅系统 PATH 可信绝对路径 ffmpeg；NoiseField 全局 12 层/估算 256 MiB RT。
- **原生命名边界**：宿主不再对普通载体强制隐藏 `decorationImage`/`maskingTarget`，但官方 BlackHole（`blendMode/maskingType/maskingTarget`）、Video（`maskingType/maskingTarget/syncFloorDepth`）、NoiseField（`blendMode`）因自定义渲染器未实现对应原生语义而显式 `hideNative`；不得宣称所有原生字段已归还。完整限制见 [SECURITY.md](../SECURITY.md) 与 [KNOWN-ISSUES.md](../docs/KNOWN-ISSUES.md)。

## 从源码构建

在 studio 目录的 PowerShell 执行：

~~~powershell
$env:ADOFAI_GAME_DIR = 'D:\Games\ADOFAI'
npm.cmd ci
npm.cmd test
npm.cmd run build
node build.mjs --tools-only
~~~

最后一条命令单独验证打包后的 MCP 和游戏通信入口。Windows 下还可运行 `python tests/smoke.py "dist/build-实际目录/PEV.Studio"`，直接用 .NET 4.8 通信代码和本机 Core 的加载器验证脉冲、全功能模板的内容与程序集指纹，无需启动游戏。构建命令会打印对应目录。若本地测试含 `Enum:` 参数，额外传入 `--host-enums "<本地目录 JSON 路径>"` 或设置 `PEV_HOST_ENUMS_PATH`。

构建引用本机 UMM 和 Managed 程序集，不分发游戏 DLL，也不会生成或携带宿主枚举目录。产物位于 studio/dist/PEV.Studio.zip。运行时桥接针对 PEV.Core 3.0.0 LTS 的内部接口；升级 Core 后应重新验证加载、信任和插入流程。
