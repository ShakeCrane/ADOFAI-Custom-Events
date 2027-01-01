# PEV.Studio 2.1.0 独立封板裁决

> **历史文档（2027-01-01 审计后）**：本文是旧版本的评估/证据，不代表当前 3.0.0 状态或承诺。当前唯一开发者契约是 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md)。


2026-12-20 · Windows · main 基点 e537ce4 · Steam build 26397875 / r150 · Core 2.1.0

**拒绝封板。** 可以保留本地候选包和修复。默认脉冲在冷启动时触发的运行时故障已修复，最终 ZIP 实测通过脚本主流程。原验收条件还要求仅靠 MCP 保证任意 AI 无幻觉、完全理解意图并交付可运行的三种包。实测可构造零诊断、能打包但调用不存在接口的脚本。原生与混合运行也尚无用户授权后实机执行的证据。没有依据解冻 Core 或 Contracts。

[原始测试输出、失败与复测日志、探针片段、逐项 SHA-256](STUDIO-2.1.0-EVIDENCE.md)

| 最终本地产物 | 字节 | SHA-256 |
|---|---:|---|
| studio/dist/PEV.Studio.zip | 1053703 | 23148B8A719D6B30B046578567A2E4B7F1B3BBD9FAF0ECB30FE6B05B9ACF14E6 |

## 阻塞证据与验收边界

1. **构建成功不能证明 JS 可以运行。** 独立桥接新建 blank 工程 audit.negative，提交 graph=null 后覆盖 script/main.js 为 `function onUpdate(ctx) { pev.nonexistent(); }`。返回 diagnostics=[]，打包 461 字节。冻结 ScriptSandbox 没有该方法。本反例未执行。workspace.ts 使用 V8 Script 解析 JS，validate 检查结构与约束，打包器检查包内容。Jint 执行、宿主状态、性能和用户意图均在这些检查之外。即使增加字面调用检查，也不能涵盖动态 JS 或语义错误。不能靠执行不可信导入来补足验证。
2. **AI 证据有限。** MCP SDK 客户端通过 stdio 获取能力、6 个同内容 Resource/参考主题和 2 个 Prompt。脚本从脉冲模板转包再导入，原生从 cookbook 提取 C# 并构建，混合从 showcase 构建。三条路径针对确定输入。未做独立外部模型盲测，未穷举每条自然语言声明、签名语义与用户意图。design_event 提醒确认时基、叠加、载体、预览和授权，不能强制模型提问或遵循回答。audit_event 是审查提示，不提供运行时证明。
3. **原生信任边界。** 最终实机中混合包到达 Core 待授权流程，未批准时插入失败。没有替用户批准程序集。独立原生包仅验证构建，混合包另有 Core 离线扫描和指纹验证。实际授权后加载、回调、撤销与退出清理仍待验收。MCP 没有游戏主线程操作、批准信任或观测播放的工具。Studio 反射对接冻结版内部成员，不能承诺其他 Core 版本兼容。
4. **签发前需要的证据。** 若仍要求绝对零幻觉，本次反例足以否决。若改为可检验的验收标准，应先明确允许的输入与运行环境，再让独立模型仅使用 MCP 完成预先定义的三类任务，记录意图澄清和真实效果断言。在隔离环境由授权人审查 DLL 后验证两种原生路径，补测物理 F8、参数编辑、节点连线、草稿切换、运行中关闭及异常恢复。未验证项不能记为通过。

## 修复记录

| 问题及影响 | 处理与验证 |
|---|---|
| 默认脉冲第一次播放进入 playMode 后被隔离 | 两次冷启动均有 onUpdate 超出 25 ms 的 Core 日志，第二次无并行套件。调用栈涉及 Jint 互操作。graph.ts 与 showcase.ts 在 onStart 创建并清除一个零尺寸透明框，提前初始化叠加调用。未提高 Core 预算。回归测试检查只有叠加图预热且没有残留。修复后两次脉冲实测均有 3 个活动对象。旧手写脚本和已导出的包不会自动改变。 |
| 删除事件与转换图共用确认位 | StudioWindow.cs 按操作区分确认，确认后消费，隐藏或切页重置。最终探针验证跨操作点击不会确认，连续同操作确认后再次点击重新等待。 |
| 工程修订、锁和历史读取的链接检查不一致 | workspace.ts 在加锁与读取前校验目录，拒绝链接或多硬链接正文及历史文件。bridge.ts 检查本地导入及素材绝对路径、父目录和文件类型。新增 junction、硬链接和相对路径回归。 |
| 写历史后正文替换失败可丢失撤销入口 | 保留上一份已提交历史，按正文摘要恢复。测试模拟正文仍停在旧版本并成功撤销。不能证明断电持久性。 |
| 原生摘要无法覆盖全部类型和签名 | 将冻结 Contracts 八份声明嵌入 native-contracts 和生成文档，验证独立 MCP 与源码参考全文一致。澄清 hybrid 信任、编译权限、冷启动预算和验证范围，修正 llms.txt 源码启动目录。 |

## 审查覆盖与剩余风险

- **发现与创作。** 15 个工具包括 get_capabilities、get_reference、list_projects、open_project、create_project、import_package、apply_changes、undo、redo、read_source、validate、simulate_graph、compile_graph、add_asset、build。主题为 overview、manifest、script-api、native-contracts、studio-workflow、cookbook。对照 CoreServices、ControlKeys、ChartCompilerHost、ScriptSandbox、EventManifest 与 DecorationParams 的自动检查覆盖能力、控制键、白名单、部分限额、回调与接口名称及保留字段。文档生成一致性不等于全部语义正确。README 和 SHOWCASE 为使用说明，模板行为另由测试覆盖。
- **工程与交互。** 静态检查 StudioWindow、Inspector、Graph、Worker 与 Playtest。未保存标记限制侧栏和切页，桥接请求串行，保存按 revision 核对，协作写入有锁。行为图仿真只计算数值，离线测试覆盖循环、断线、参数重命名、触发重叠和回放。未手工遍历每个控件。工程根目录及工具链必须可信，路径检查与实际 I/O 分离，不能保证对抗同时替换文件的本地进程。摘要锁不覆盖任意外部素材改写。
- **导入与构建。** ZIP 先检查名称、大小、类型、冲突和清单，文本按编号传输，资源独占创建。导入路径不调用脚本、不加载 DLL，测试覆盖惰性、损坏归档、目录链接、冲突和七包往返。buildNative 默认关闭。显式编译时使用生成工程、编号 C#、受控引用、禁用分析器及目录级构建设置。dotnet 具有本机用户权限，临时目录不提供操作系统沙箱。独立分发仍需 Node、Python、游戏和 UMM，编译还需 SDK 与 net48 引用。
- **谱面。** 静态核对已保存路径、脏状态、依赖锁、内容指纹、冲突、会话内自有副本替换与同步失败回退。安装会写入谱面目录并重开，原撤销栈清空。插入委托 Core 创建实例。异步加载失败、突然退出、外部写入和任意第三方模组组合未获零损坏证明。
- **实机。** 使用独立复制的游戏、Core DLL、最终 ZIP、临时 UMM 探针、隔离工程根和新建 LevelData。探针跳过最近文件记录，反射显示窗口、切页、调用构建和 Playtest，真实运行 Unity 编辑器。脏谱拒装后验证撤销重做，切换测试谱前仅在副本内清除合成谱脏标志。脉冲、频谱、镜头均成功插入地板 1 并播放，1.2 秒时活动叠加对象为 3、5、0。没有量化镜头位移或像素结果。最终 Core 无脚本故障，Unity 有 Discord 初始化错误，记录了正常 Shutdown。没有物理按键或鼠标验收。

## 自动化与红线

环境为 Node v24.19.0、Python 3.11.4、.NET SDK 10.0.301。ADOFAI_GAME_DIR 指向本机安装。以下各组存在重叠，不合并统计。

| 检查 | 结果 |
|---|---|
| studio 下 npm run build、npm run check、npm test | 构建 0 错误 0 警告，类型检查通过，66 通过、0 跳过 |
| node build.mjs --tools-only | 2/2 |
| 另解压到仓库外中文目录，以 STUDIO_MCP 与 STUDIO_BRIDGE 指向解压入口，node --import tsx --test tests/bridge.test.ts tests/mcp.test.ts | 2/2。测试客户端使用开发依赖，服务入口来自独立包。ZIP CRC 正常，17 个文件与运行副本及独立目录逐字节一致 |
| python -B tests/smoke.py 解压后的模块目录 | net48 客户端中文往返，pulse 和 showcase 的 Core 内容及适用的程序集指纹相符 |
| 根目录 python -B -m unittest discover -s tools -p test_v2_suite.py -v | 15/15。直接执行该文件不会自动运行 unittest |

前后 `git diff v2.1.0 -- src/PEV.Contracts/ src/PEV.Core/` 为空，`git diff events-v2.1.0 -- template-events/` 为空。真实 Mods 前后 130 个文件的路径及 SHA-256 一致。Core DLL 为 `BB0BD2CBC5CD6095220E9C49252563E441E11459FA1B59CBDE24FEEF6C72A631`。未使用个人谱面。隔离目录与本次构建暂存已清理，未发现本次游戏、Node、Python 残留，保留既有无关进程。原有 .work/ 未跟踪且未纳入提交。ZIP 按仓库忽略规则保留在本机，源码、测试、文档与证据本地提交，不推送、不打标签、不发布。
