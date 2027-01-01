# PEV.Core 2.1.0｜LTS 基线验收与跨机签发（历史；非 3.0 验收）

> **2027-01-01：** 本文件是 2.1.0 时代的历史验收记录，不证明 3.0.0 当前状态；其链接与
> 路径可能已随 Host 迁移/历史重写失效。当前承诺只看 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md)，
> 当前证据与未闭合项见 [THIRD-PARTY-AUDIT-2027-01-01.md](./THIRD-PARTY-AUDIT-2027-01-01.md)。

2026-12-18，基于 main 的 `4ed8ab2`（源码相对 `35b3a6a` 升级完成，验收后零代码改动）。范围：[技术决议 001](./LTS-DECISION.md)。**当前 Windows x64 宿主的 `v2.1.0` LTS 基线已完成本机全量回归与第二台实体 Windows 机跨机复验，正式签发冻结标签 `v2.1.0`。** 事件 v2 与独立对象 v1 作为长期兼容基线。尚未向 Steam Workshop 公开发布。

## 实际交付与结论

- 安装包只有 Info.json、PEV.Core.dll、PEV.Contracts.dll、Jint.dll、Acornima.dll。七个特效包独立构建。测试驱动、非事件对象示例和诊断代码不在发行包内。DOTween 等宿主依赖取自游戏。契约文件版本为 2.1.0.0，程序集绑定身份仍为 2.0.0.0。
- 普通谱走原生逻辑；扩展谱按文档锁定来源，保存、另存、复制、撤销和导出均保留可解释范围以外的数据或拒绝不安全的操作。无需安装对象模块也能保管和打包有效的独立对象清单。
- 事件作者负责声明、视图、算法、数据版本和外部依赖。核心只负责通用转换和游戏必须统一裁决的状态。独立对象由用户另装 UMM 模块；不需要空事件、砖号、事件图标或核心分支。协议不保证任意物体自动拥有游戏内建的编辑器或序列化能力。

| 本次产物 | SHA-256 |
|---|---|
| PEV.Core-2.1.0.zip | `9CDCCE81CB18C7A6F61108047F0F99A805A22EF550F896B23A981D930979325B` |
| PEV.Core.dll | `BB0BD2CBC5CD6095220E9C49252563E441E11459FA1B59CBDE24FEEF6C72A631` |
| PEV.Contracts.dll | `19010D8FFB95541DE66E5D47923CC0C150C02FFDB84A9B2F71CCB4EF716CE006` |

## 验证对象

本机 Steam build 26397875，Unity 6000.3.25f1，UMM 0.32.5，.NET Framework 4.8 目标，游戏内 Unity Mono / D3D11，AMD Radeon RX 6750 GRE。Assembly-CSharp.dll SHA-256：`EC0D7C3889696C5605D6DB4F443FD387F8668A90BA7B4DD2A1A2DA64B5ADA5BC`。实机指真实游戏进程、独立安装副本和自动驱动；窗口隐藏，使用原生保存、撤销、加载、渲染和导出方法，保存对话框由探针提供目标路径。对照保留相同的 UMM 与测试驱动，不装 PEV。

## 回归与实机结果

| 对象 | 结果 | 验收内容 |
|---|---|---|
| 无头回归 | 96/96 | 包括原 34 项、P01–P25、C01–C06、对象协议、编译、编辑、导出和生命周期回归。 |
| 工具链 | 10/10 | `tools/test_v2_suite.py`；声明、打包、摘要等检查。 |
| 二进制兼容 | 497/497 | 从 2.0.0 发行契约提取的 ABI 基线，每项均在候选中保留。Windows 打包同时检查 ABI 和版本。 |
| 发行版与对照 | 9/9 进程完成 | 两次不装 PEV；七次使用上表 ZIP，分别为 core、return、save、world、create、absent、restore。均返回 DONE。 |
| 诊断版，当前七包 | 36/36 | 单独编译含诊断代码的构建，覆盖七包合用、加载到卸载及主子谱素材。 |
| 诊断版，原版七包与附件 | 37/37 | 2.0.0 七个包保持原字节，另外安装独立附件声明包。覆盖旧包与新声明共存。 |

| 便携复验包跨机验证（第二台 Windows 实体机） | PASS（2/2 进程 + 0 报错） | 独立 Windows 11 25H2 + Intel Core Ultra 5 338H + Intel Arc B370 实机运行 `Verify.ps1`；`absent` 与 `restore` 均 `DONE`，重导出 `main.adofai` 与 `curve.bin` 逐字节一致，前后二进制 SHA-256 零变化。 |

2.0.0 发行版 PEV.Contracts.dll 的 SHA-256 为 `9D2FCA427361E7E6A65B305D4661D83395719673E64D462EB25DA278952176F0`。除检查签名，还只引用这份旧契约编译 [LegacyCallSite](../tools/abi/LegacyCallSite.cs)，在新宿主的 Unity Mono 实际调用，记录为 `PASS object legacy`。保留 IGameSignals 不带 owner 的订阅、原整数 Score 和构造函数、RewindContext 双参构造；可空实况分数另用 LiveScore。

### 普通谱与新增事件

同一谱在两组对照中检查编辑、试播、返回。单装核心和从扩展谱返回后，目录条目 57，AudioListener.volume 为 0.5，相机正交尺寸 5，四个判定样本均为 XPerfect、XPerfect、PerfectMinus、VeryLate。保留原生注释和撤销，普通谱不写扩展根。两组中原生保存文件及解压的 main.adofai 均与各自对照逐字节相同。独立打包的 [Trace](../tests/PEV.GameProbe/TracePackage) 和旧脚本同场，日志记录 `LENS-START:1.25`，相机 5 → 6.25 → 5，导出归档含脚本。

六对真实相机帧均非黑屏。960 × 540，RGB 通道绝对差均值（满量程 255），编辑 / 试播 / 返回：空载 0.4401 / 1.2764 / 0.3913；扩展谱退出后 0.4708 / 1.0068 / 0.4280。采样帧不锁步；这不证明逐像素、音频波形或全部手工操作等价。

锁文件、替换失败、另存和新建失败、临时解码和读谱失败均检查了原文档或原文件。主子谱导出遇缺文件、错 SHA 保留原归档；补齐后，子谱独有的包和嵌套文件能随归档重开。

### 核心封存后增加独立对象

[测试脚本](../tools/test_game.ps1) 先解开并记录候选 DLL 和旧七包摘要，再单独编译 [PathModule](../tests/PEV.Proof/PathModule.cs)。它只引用封存的契约、Unity 和 UMM，无核心项目引用，登记 `PEV.Proof/path`。载荷是两个坐标点，素材为 curve.bin。模块在 UMM OnUpdate 计算两点距离；没有砖号、事件载体或按钮。它是独立安装的 UMM 模块，不能靠谱面注入任意 DLL。

1. **create**：空谱创建、编辑、撤销与重做，拒绝旧修订和旧会话写入；同名登记冲突时暂停，冲突解除后恢复。调入其他谱、读谱失败以及新建失败不夺走当前对象；成功新建后清空。
2. **absent**：完全卸下模块再启动，重存前后按 ReadAllText 比较，谱面全文一致。导出的 absent-objects.adozip 含 main.adofai 和 curve.bin。磁盘谱面带 UTF-8 BOM，归档内不带；去掉 BOM 后两者字节相同。
3. **restore**：装回模块，在另一目录解压重开，验证载荷与实际运行帧，拒绝试播写入。另存目标的同名文件内容不对时暂停并保留记录；补正确文件重开后恢复。

前后两份 SHA-256 清单一致：核心、契约和七个 2.0.0 发行包均未改动。这里验证的是**同机不同进程和目录**。

**便携复验包补测（另两次本机启动）**：从上一步的 absent-objects.adozip 出发，不带源谱目录和工程。首次无提供器重存、导出，复核新旧两份归档中的 main.adofai 与 curve.bin 各自逐字节相同；第二次装回提供器，试播、错素材暂停与恢复通过。两次启动前后实际安装副本中的核心和契约 SHA-256 相同。此补测独立于上表 9 + 2 次运行，不能代替换机。

### 诊断版与历史包的边界

两组诊断另查了非零音画校准、音量叠加和恢复、控制与判定、相机通道、信号回调异常、脚本预算、整砖复制到缺包谱再重开、纯游玩原生授权，以及卸载后两个虚拟号的 CopyShallow。换谱会先停止自有页签动画，再销毁 UI；实机驱动走游戏的场景过渡。最终 11 份游戏日志未命中空引用、失效引用、缺方法、类型加载、Harmony 补丁失败、未处理异常或 DOTween 告警筛查。故意触发的脚本超限和异常仍有诊断输出。运行前后核对的 17 项游戏偏好一致。

2.0.0 的 ColorGrading 把 lutFile 当普通字符串，也没有实现 IExportAssetProvider。只装旧七包，核心无法判断该字符串需要随谱交付。保留旧包的谱可另加 [ChartAttachment](../examples/ChartAttachment.event/manifest.json)，在用到文件的谱中填写相对路径；主谱和子谱都已实测。当前调色包自行报告素材。不同指纹的版本不能直接覆盖混用。

## 对照 35b3a6a 复审的 19 类问题

复审中的 P01–P25 和六个对照已纳入 [RegressionProbes.cs](../tests/PEV.Core.Tests/RegressionProbes.cs)。下表给出关键落点；编号为问题分类，并不表示每个分支都经过实机覆盖。

| 编号 | 处理方式 | 可复核入口或验证 |
|---|---|---|
| 01 | 全域识别虚拟类型。卸载注册表后仍能识别、复制并拦截未编码行。 | [LevelStorage](../src/PEV.Core/Storage/LevelStorage.cs)；P01–02，两种虚拟号的真实 CopyShallow |
| 02 | 只有目标文件实际替换成功、回执与当前谱一致才能重载。新建、取消、另存失败不丢旧文档。 | [ChartSave](../src/PEV.Core/Loading/ChartSave.cs)；实机锁文件、解锁重试、新建失败 |
| 03 | 同包迁移先整批验证，避免成功行和失败行分用同一份新锁。 | [导入](../src/PEV.Core/Storage/LevelStorage.Import.cs)；C04、P06、P07 |
| 04 | 区分缺字段、显式空值、未知值和显示默认值；严格校验数字及 JSON 尾部，保留无法解释的原件。 | [EventInstanceData](../src/PEV.Core/Storage/EventInstanceData.cs)；P03–05、P11、P21 |
| 05 | 按实际编辑值冻结剪贴板，粘贴重新绑定来源并分配 UID，不得借另一包的装饰字段写入。 | [整砖实机探针](../src/PEV.Core/Diagnostics/PasteProbes.cs)；P08、P09、P14 |
| 06 | 行来源、依赖锁和唯一候选共同决定绑定。加载和导出复用同一选择规则，文件名不能压过内容。 | [PackageSelection](../src/PEV.Core/Loading/PackageSelection.cs)；P13、Loading_ExplicitSourceAndAmbiguity |
| 07 | 动作和装饰都检查保存结果，保护宿主键，保留真实标签；普通图片路径不能独自证明载体身份。 | [编码](../src/PEV.Core/Storage/LevelStorage.Encode.cs)；P12、P15–16、P20、P24 |
| 08 | 编译按包提交，越界、未知字段、错误阶段或无效提交导致本批撤回。即时只接受 Flash、Bloom，编译期另支持 SetConditionalEvents。 | [ChartCompilerHost](../src/PEV.Core/Bridge/ChartCompilerHost.cs)；P23、LTS_CompilerBatchAndScriptFeedback |
| 09 | 逐谱解析主、子世界；可信原生提供器在临时上下文收集声明。缺必需文件、错摘要、路径冲突时保留原归档。 | [导出清单](../src/PEV.Core/Editor/ExportManifest.cs)、[归档](../src/PEV.Core/Editor/ExportArchive.cs)；P22、world、两组 LUT 探针 |
| 10 | 解码只暂存，加载成功才切换文档；读子谱和打开失败不夺走当前会话。 | [Plugin](../src/PEV.Core/Plugin.cs)；Loading_DecodeScope、create |
| 11 | 过期编辑与资源句柄失效。对象提交核对主线程、文档、状态和修订号。 | [ObjectHost](../src/PEV.Core/Objects/ObjectHost.cs)；P10、Storage_UndoCopyKeepsIdentityButRevokesMutation |
| 12 | 结构操作预验证、失败回滚。动作只选一个，装饰支持多选。旧 BeginTransaction 是撤销分组，不保证撤销调用者的任意外部副作用。 | [EditorTransactionHost](../src/PEV.Core/Editor/EditorTransactionHost.cs)；实机复制、撤销、重做、预览与控件 |
| 13 | 统一处理类型、显示名称、图标、选项及槽位冲突。换谱定向终止自有页签动画。 | [ChartEventPalette](../src/PEV.Core/Editor/ChartEventPalette.cs)；编辑器注册与快速切谱、日志检查 |
| 14 | 按启用状态、时刻和原谱顺序触发；处理零时刻、回退和重复试播。 | [TriggerSchedule](../src/PEV.Core/Runtime/TriggerSchedule.cs)；P18、LTS_EnabledScriptSlicesAndTimedTriggers |
| 15 | 模块、编译、运行和对象拥有不同的资源作用域；退出试播释放本轮申请，异常撤回订阅。 | [ScopedServices](../src/PEV.Core/Runtime/ScopedServices.cs)；P19、实机信号异常、相机通道与卸载检查 |
| 16 | 判定调用按原始单位换算、倍率只应用一次；区分输入锁、合成前进、死亡和免死状态。 | [GameJudgmentHost](../src/PEV.Core/Bridge/GameJudgmentHost.cs)；[桥接回归](../tests/PEV.Core.Tests/BridgeRegressionTests.cs)、P25 |
| 17 | 分离音画校准；音量叠加后恢复当前宿主值；校验渲染回调、装饰显隐及释放。 | [实机桥接](../src/PEV.Core/Diagnostics/BridgeProbes.cs)；CLOCK、AUDIO、DECORATION、CAMERAPASS |
| 18 | 授权摘要与内容锁分离，按已读快照加载，预检程序集身份冲突，脚本使用执行和内存预算。 | [NativeImage](../src/PEV.Core/Loading/NativeImage.cs)、[加载回归](../tests/PEV.Core.Tests/LoadingTests.cs)；信任、脚本超限探针 |
| 19 | 明确 required / optional、设置声明只提供布尔、扩展查询只查宿主服务。修复旧订阅、分数与倒带构造签名，独立定义对象登记。 | [ABI 检查](../tools/check_contracts_abi.py)、[旧调用方](../tools/abi/LegacyCallSite.cs)、[对象协议](../src/PEV.Contracts/Objects/ObjectContracts.cs) |

## 跨机签发记录（第二台实体机）

2026-12-18 `11:42:46+08:00` – `11:43:16+08:00`（耗时 31 秒），在第二台独立 Windows 实体机上使用同一份便携复验包完成跨机实机复验并通过全部校验：

| 项目 | 实测记录 |
|---|---|
| 验证机器 | 主机名 `SHAKECRANE`，Windows 11 专业版 25H2（Build `26200.7705`），Intel Core Ultra 5 338H，Intel Arc B370 GPU，PowerShell `7.7.1` |
| 游戏与 UMM | Steam build `26397875`（`Assembly-CSharp.dll` SHA-256 `EC0D7C3889696C5605D6DB4F443FD387F8668A90BA7B4DD2A1A2DA64B5ADA5BC`），`UnityModManager.dll` SHA-256 `63E5BAF7B1738E4091B5FD17CCB738ECDB4D1DBF246061DFD55DC52835D52691` |
| 输入复验包 | `PEV-2.1.0-TransferCheck.zip`（SHA-256 `F3880A2207238B243DE1FBCA81EEF7A0E686923F5CB4758BF649F6D9D8AA5BB4`），内含核心包 SHA-256 `9CDCCE81CB18C7A6F61108047F0F99A805A22EF550F896B23A981D930979325B` |
| 实机结果 | `Verify.ps1` 退出码 `0`；`result.txt` 为 `PASS absent + restore; byte-identical re-export`；`absent.txt`（5/5 PASS + `DONE`）与 `restore.txt`（10/10 PASS + `DONE`）；`absent.log`（131 行）与 `restore.log`（146 行）均 **0 致命异常** |
| 二进制一致性 | `before.sha256` 与 `after.sha256` 完全一致：`PEV.Core.dll` = `BB0BD2CBC5CD6095220E9C49252563E441E11459FA1B59CBDE24FEEF6C72A631`，`PEV.Contracts.dll` = `19010D8FFB95541DE66E5D47923CC0C150C02FFDB84A9B2F71CCB4EF716CE006` |
| 回传证据包 | `PEV-2.1.0-TransferCheck-Evidence-SHAKECRANE-20261218.zip`（SHA-256 `03E9B97E8261368D578D82E7992B383C2E59C543F1172B2C39DE444C5713E6CA`，报告目录 `Report-6252ab0d69f04bfa93250f18bbf29ad5`） |

## 签发边界与复验

**跨机 LTS 基线 `v2.1.0` 已正式签发并冻结（覆盖本机 AMD Radeon RX 6750 GRE 与第二台实体机 Intel Arc B370 两套 Windows x64 + D3D11 宿主）。** 验收只覆盖上述 Windows 宿主与公开协议（事件 v2 + 独立对象 v1）。原生包经授权后与游戏同进程，脚本预算不提供进程隔离。未声明的字符串不当作文件名猜测。编译白名单不等于任意谱面重写或烘焙。Workshop 不接受的子目录不作扁平化替换，拒绝交付。未向 Workshop 实发，未覆盖非 Windows 平台或未来游戏破坏性更新；若未来宿主破坏兼容、出现数据损坏或安全漏洞，仅维护宿主适配与安全修复，保持公开协议向后兼容。

在另一台相同游戏版本、已装 UMM 的 Windows 机器上，使用本次 ZIP 和导出的归档，**不复制开发机原谱目录**。核对 SHA-256，单独解压每个归档；验证普通谱、脚本镜头和子谱素材。对 absent-objects.adozip 先在无提供器时保存导出，再装独立模块重启，检查两点、curve.bin 摘要和试播；替换为同名错误文件时应暂停，恢复后重开。保留第二台机器的版本、日志及文件摘要。不要用重新构建的核心代替待签发文件。

本轮另交付本地复验包 PEV-2.1.0-TransferCheck.zip。解压到游戏目录外，按其中 README.zh-CN.md 执行 Verify.ps1 即可完成上述无提供器、恢复与素材核对，另有三个附加归档供手动复核。复验包中的驱动和模块仅用于临时副本。

### 从源码复跑本机测试

在仓库根目录使用 PowerShell 7。先正常运行并关闭安装了 UMM 的游戏。设置实际游戏目录，保留 dist/release-2.0.0 中的原始 ZIP 和恰好七个旧包。以下命令在新目录重建，避免覆盖已验收的 ZIP。若只验证现有产物，可跳过构建，将 $candidate 指向其目录。每步成功后再继续。

```powershell
$env:ADOFAI_GAME_DIR = 'D:\Program Files (x86)\Steam\steamapps\common\A Dance of Fire and Ice'
$run = Join-Path $env:TEMP ('PEV-Verify-' + [guid]::NewGuid().ToString('N'))
$candidate = Join-Path $run 'release'
python -B tools/restore_dependencies.py
python -B tools/build_release.py --game-dir $env:ADOFAI_GAME_DIR --out $candidate
python -B tools/test_v2_suite.py
dotnet build tests/PEV.Core.Tests -c Release "-p:GameDir=$env:ADOFAI_GAME_DIR" -p:NuGetAudit=false
& 'tests/PEV.Core.Tests/bin/Release/PEV.Core.Tests.exe'
$zip = Join-Path $candidate 'PEV.Core-2.1.0.zip'
$out = Join-Path $run 'game'
pwsh -NoProfile -File tools/test_game.ps1 -GameDir $env:ADOFAI_GAME_DIR -CoreZip $zip -LegacyDir dist/release-2.0.0 -Output $out -Diagnostics
python -B tools/check_contracts_abi.py (Join-Path $out 'frozen/PEV.Core/PEV.Contracts.dll')
```

检查 before.sha256 与 after.sha256、九个场景的 DONE、suite.txt 与 legacy-suite.txt 的 SUMMARY，并核对截图和游戏日志。脚本只在临时游戏副本部署，退出后移除副本并还原所跟踪的用户设置。测试模块只在设有 PEV_GAME_PROBE_DIR 的测试进程启用，不随发行包启动。
