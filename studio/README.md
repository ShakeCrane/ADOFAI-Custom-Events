# PEV Studio · 事件工坊

独立的 Unity Mod Manager 模组。进入 ADOFAI 关卡编辑器，按 **F8** 打开或收起。工坊编辑 .event 包；选砖、事件实例、轨道、音频、播放和撤销谱面操作由 ADOFAI 与 PEV.Core 处理。游戏外只有工程工具与 MCP，没有另一个播放器。

## 安装

1. Windows 上安装 Unity Mod Manager、启用 PEV.Core 3.0.0（`v3.0.0` 正式版尚未发布，此处指本地构建的候选包）。确保游戏启动时 PATH 可找到 Node.js 22.18+（node）和 Python 3.11+（python）；安装后重启 Steam 使其读取新环境。编译 C# 另需 .NET SDK 和 net48 引用程序集。
2. 退出游戏，将发布目录中的 **`PEV.Studio-3.0.0.zip`**（单独构建时为 `studio/dist/PEV.Studio.zip`，ZIP 内根目录均为 `PEV.Studio/`）解压到游戏的 Mods，确认 Mods/PEV.Studio/Info.json 存在。启动游戏，在 UMM 启用 PEV Studio。无需 npm install 或启动网页。
3. 打开一张已保存的测试谱面，选一块地板。按 F8 → 新建工程 → 填工程名与唯一包 ID。脉冲、镜头震动、音频频谱、空白事件可直接用图编辑；[全功能示范](SHOWCASE.md) 是带原生源码的混合包。也可填写 .event 的本地绝对路径导入新副本。

## 创作与试放

- 在参数面板维护字段，在行为图编辑节点和连线。切换事件、标签或同步前先保存各页草稿。工程撤销/重做只处理已保存的工程修订。
- 源码页可查看已保存的图生成的 JS，或确认后转换成手写脚本。可编辑 JS、C#、Shader 等文本，按包内相对路径添加二进制素材。清单页直接编辑 schema 2 JSON。导入只读取文件，不执行脚本，不反编译程序集或重建图。
- 构建与试放 → 检查诊断 → 打包现有文件，首次构建全功能示范或改过 C# 时选 **编译 C# 并打包**。只对已审查的可信源码执行编译。临时工程隔离编译输入，dotnet 仍以当前用户权限运行。导入、编译和在 Core 中批准 DLL 是三个独立操作。打包复用仓库 tools/pack_event.py；生成的 .event 不含工程历史和节点布局，保留工程才能继续编辑行为图。
- 先保存测试谱。**安装到当前谱面会写入谱面目录并重开谱面，游戏的撤销历史会清空。** 按提示操作，需要时按 F8 收起工坊，在 Core 中确认原生包指纹。选中一块允许放置的地板，回工坊点「插入至所选地板」，再按 F8 用游戏原生播放。谱面保存由用户控制。工坊不会代替用户批准任何程序集。

默认工程目录为用户主目录下 PEV-Studio，可用启动前的环境变量 PEV_STUDIO_HOME 改为绝对路径。每个工程有 project.pevproj、files/、.studio/ 历史，产物在 dist/<工程名>.event。备份时复制整个工程。服务通过私有管道通信，首次打开工坊时启动。

## MCP（stdio）

将以下路径改为解压后的实际位置。游戏和 MCP 使用相同用户或设置相同 PEV_STUDIO_HOME；如需由 Agent 编译 C#，为 MCP 进程设置 ADOFAI_GAME_DIR 为游戏根目录。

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

1. **能力与规范发现**：先调用 `get_capabilities` 获取 PEV.Core 3.0.0 candidate 的全部 14 项能力、10 个控制键、白名单原生事件、14 种参数类型、沙箱预算、意图决策矩阵与 7 个官方示例索引；按需调用 `get_reference(topic)`（支持 `overview` / `manifest` / `script-api` / `native-contracts` / `studio-workflow` / `cookbook`）或直接读取 MCP Resources（`pev://spec/<topic>`）。内置 MCP Prompts `design_event` 与 `audit_event` 可直接引导 Agent 先与用户对齐意图再动手创作或逐项审查。离线 AI 参考（含冻结版 Contracts 声明）同步打包在 `AI-EVENT-SPEC.md`（仓库位于 [docs/AI-EVENT-SPEC.md](../docs/AI-EVENT-SPEC.md)，索引见 [llms.txt](../llms.txt)）。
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

确认差异后改为 dryRun: false。写入、undo、redo、add_asset、build 必须携带当前 revision，冲突时重新读取并合并。游戏里点「重新载入 / 同步 MCP」。read_source、compile_graph、simulate_graph、simulate_script、validate 可读源码、生成代码、计算单次触发数值、试跑手写/编译后 JS 的完整生命周期（含 onRewind 残留与 isStartReplay 检查）以及零执行静态检查工程（含 `pev.*` 接口与原版动作白名单检查）。**`simulate_script` 默认禁用：Node vm 不是安全边界；只有人类显式设置 `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1` 才用于自写/已审计脚本。** simulate_graph 与 simulate_script 不加载谱面。build 的 buildNative 默认关闭。外部 MCP 进程编译原生代码时，须在该进程环境中设置 ADOFAI_GAME_DIR 指向安装了 Core 的游戏根目录。离线校验与模拟能提前拦截接口误用和倒带残留，但最终实机表现与 Jint 帧耗时仍应以游戏内试放为准。MCP 不能直接改动正在编辑的谱面。

## 从源码构建

在 studio 目录的 PowerShell 执行：

~~~powershell
$env:ADOFAI_GAME_DIR = 'D:\Games\ADOFAI'
npm.cmd ci
npm.cmd test
npm.cmd run build
node build.mjs --tools-only
~~~

最后一条命令单独验证打包后的 MCP 和游戏通信入口。Windows 下还可运行 `python tests/smoke.py "dist/build-实际目录/PEV.Studio"`，直接用 .NET 4.8 通信代码和本机 Core 的加载器验证脉冲、全功能模板的内容与程序集指纹，无需启动游戏。构建命令会打印对应目录。

构建引用本机 UMM 和 Managed 程序集，不分发游戏 DLL。产物位于 studio/dist/PEV.Studio.zip。运行时桥接针对 PEV.Core 3.0.0 的内部接口；升级 Core 后应重新验证加载、信任和插入流程。
