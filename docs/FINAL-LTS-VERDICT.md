# PEV 3.0 最终技术裁决（FINAL LTS VERDICT）

## 第一页：给项目主创的大白话结论

### 1. 能不能放心封板？

**CONDITIONAL GO（有明确条件的 GO，不是无条件 GO）。**

可以放心封板的是一件事：**代码结构已经从根上换了轨**。从 3.0.0 开始，`PEV.Core` 不再自己实现一整排
游戏时钟、星球、判定、音频、相机等服务；这 10 个游戏适配文件已实际迁到独立的
`PEV.Host.ADOFAI`。`PEV.Core` 只在启动时加载它、把服务接到一个很薄的内部网关、并保留存储/
信任/生命周期/编辑器/仲裁这些“游戏做不到”的底座。旧 2.0/2.1 事件包仍然能运行：我在隔离游戏
副本里用 3.0 Core + Host 跑完了旧的 `test_game51`（加载、编辑、保存、导出、跨谱、缺包、撤销、
返回普通谱）并得到 `PASS`。

**还不够无条件封板的条件只有两项，都是诚实的环境/验证边界：**

- Unity 许可证 `exit 198` 尚未激活，所以需要 Unity 重建的 `Stencil` 硬裁剪 bundle 没有重新编译；
  `.shader` 源码/生成器已准备，但当前 bundle 里没有它。**这不影响今天能跑的 alpha 轮廓遮罩**，
  但“Native SpriteMask 硬裁剪完全生效”还不能算完成。
- 100% 交互矩阵（所有按钮/面板/截图）没有做穷尽式人机验证；我做了实际隔离实机截图和自动
  harness，但仍有类型/设置未被逐一截图。未测的都列在第 4 节，没有写成通过。

**因为还有 P0 条件未闭合，本轮没有合并 `main`、没有覆盖本机正式 `Mods\`，也没有发布 Latest
Release。** 只把新分支/预发布包作为候选交付；你考完试激活 Unity 许可证后，按 §5 的步骤补齐
Stencil 和最后一轮实机，即可把它推成正式版。原 `v2.1.0`、旧事件包和旧标签都没有被改写。

### 2. 最终架构（一张图）

```text
┌────────────────────────────────────────────────────────────┐
│ .event 事件包（脚本 / 已授权 C#）                          │
│  · 事件自己的业务、参数、素材、算法                        │
│  · 只依赖 PEV.Contracts，必要时直接拿 Host 的公开 view     │
└───────────────────────────┬────────────────────────────────┘
                            │
┌───────────────────────────▼────────────────────────────────┐
│ PEV.Core 3.0（微内核，几乎不随游戏更新改）                 │
│  存盘/UID/信任门/加载隔离/生命周期/编辑器事务/最小仲裁     │
│  HostRuntimeGateway：只负责把游戏服务接到 Host             │
└───────────────────────────┬────────────────────────────────┘
                            │ 同一个 PEV.Core 安装目录，启动时加载
┌───────────────────────────▼────────────────────────────────┐
│ PEV.Host.ADOFAI 3.0（唯一懂 ADOFAI/Unity 的层）            │
│  装饰/粒子/文字/轨道/星球/相机/时钟/判定/输入/音频适配     │
│  所有 Harmony 补丁、原生存取、版本兼容别名都在这里          │
└───────────────────────────┬────────────────────────────────┘
                            │
              原生 ADOFAI / Unity 组件（r150）
```

- **永远不动的层**：`PEV.Contracts` 已发布成员的签名/枚举/ABI（497 项检查）；manifest schema 2；
  UID 与存储规则；Core 的信任/生命周期协议。新能力只追加，不删除、不改旧方法。
- **随 ADOFAI 更新只改这一层**：`PEV.Host.ADOFAI` 中字段映射、私有访问、补丁。对外旧名字保留，
  更新映射表即可；旧事件二进制不需要重编译。
- **扩展机制**：不承诺“一个接口枚举未来所有 API”。Host 的每个原生 view 都公开真实 `Native`
  组件，冷门能力可直接操作原对象；新功能以 Host 的追加接口/新 view 交付，通过既有
  `TryGetExtension<T>` 发现，`PEV.Core`/`PEV.Contracts` 无需改动。这样既不是“极简内核让每个
  作者重复造轮子”，也不是“接口没写就永远做不到”的穷举陷阱。
- **加载关系**：Host 编译时引用 Core/Contracts（`Private=false`），Core 只通过反射加载 Host；
  不存在 Core→Host 的编译引用和循环。3.0 的 Core ZIP 里包含 Host DLL；**事件包不再携带 Host**，
  包内引用会被解析到已安装的同一个 Host。缺失/版本不符会失败关闭，不会悄悄跑第二份。

### 3. 之前每个痛点现在是什么状态

| 痛点 | 现在 | 证据/说明 |
|---|---|---|
| `PEV.Core` 里“半套游戏包装” | **已解决（代码层）** | 10 个 Bridge/Output 实现文件已 `git mv` 到 Host；Core 只留 `HostRuntimeGateway` 转发和批次接口。新测试确认 Core 没有 Host 编译引用、没有这些类型。 |
| `maskingTarget` 被 `pev2:` 抢占 | **有明确边界、未偷偷迁出** | 反编译 r150 证实原版会丢未知 JSON、未知顶层字段、跨谱复制不带走 EditorComment、`components` 是 Pro-only；不存在“免费空位”。为了不丢谱面数据，保留旧载体并永久只读兼容。这仍是已知缺陷；要彻底迁出必须由你接受再占 `tag` 等字段或接受“必须安装 PEV”的新格式。 |
| NoiseField 像不像真装饰 | **部分解决，仍有限制** | 它仍是原生 AddDecoration 对象，位置/缩放/旋转/层级/复制/撤销走原生；**但**自有 GPU 效果层还没有接上原生 `maskingType`/`maskingTarget`/`blendMode`，这三项仍隐藏，不能在 manifest 里假开放。Stencil 源码已准备但被许可证阻塞，不能说已生效。 |
| NoiseField 靠反射读粒子 | **已解决代码路径** | 原手写 `FindHostType`/`BindingFlags`/`GetField` 全部删除；改用 `IParticleHost` 的枚举、快照、租约式显隐恢复。运行态粒子截图未单独覆盖（见 §4）。 |
| 穷举陷阱 | **已选定第三路线** | 微内核只保留稳定底座；游戏能力全部在 Host；旧 Contracts 不再增长；每个对象有 `Native` 逃生口，新能力只追加 Host 接口，Core/Contracts 不动。 |
| `shape=Mask` invert 横条 | **已修复并在 3.0 隔离实机验证** | 原因：反色条带的 `+0.35px` 双向 bleed 让 BuildSources 的 inverse byte 超出 23..30 合法带；改为 inverted 负 bleed。`star-invert-flat.png` 与 `star-normal-flat.png` 一致，无横条。 |
| AddText 960×540 糊成色块 | **已修复并实机验证** | 原先把 960×540 整个画布缩成 64×36；现在先按原始尺寸捕获，按 alpha 墨迹边界裁切再缩到最长 96，并把裁切 UV 映回目标四角。实机 alpha 为 96×47，能看出 `PEV`；默认 coast 大扰动仍会按噪声算法扭笔画，低 coast 设置下图字清晰。 |
| Unity 许可证 `exit 198` | **BLOCKED** | 未重建现有 `.bundle`，没有绕过或篡改许可证；生成器/10 个 `.shader` 已加入默认不改变的 Stencil 属性，重建后才会生效。 |

### 4. 到底哪些是真的在游戏里跑过并看过图？

**真实隔离游戏内跑过（一次性 `%TEMP%\PEV-Probe-*` 副本，完成后进程已终止）：**

- 旧 2.0/2.1 兼容 harness：3.0 Core + Host 运行 `test_game51` 全部流程，`PASS.`；这是 Host 加载、
  Host 补丁、旧事件服务转发的最强运行证据。
- NoiseField 3.0（不带 Host 的包，Core 从 PEV_CORE 安装目录加载 Host）：`star-target / star-normal /
  star-invert / text-target / text-normal` 与三个低 coast 对照共 8 个场景，全部 `DONE`、截图由
  `Camera.Render()→ReadPixels` 写入，并被我实际读图检查。证据图在
  [证据目录](<E:\Project\ADOFAI-Custom-Events\docs\evidence\v3-noise-mask\README.md>)。
- 实机打印确认 AddText `rect=960×540, fontSize=100`；alpha 位图 96×47 可读为 `PEV`。

**只做过无头/静态编译，不能说实机通过：**

- 全部 7 个 3.0 事件包的无头打包/校验；Studio 的 67 项 TypeScript/MCP 测试通过、2 项因
  `ADOFAI_GAME_DIR` 条件跳过；Studio npm build 通过并生成 `PEV.Studio.zip`。
- Core 无头回归 **97 pass / 0 fail**（其中 1 项为新增的 Host gateway 检查）；
  `PEV.Contracts` ABI 497 entries 全过；三个构建 0 警告/0 错误。
- Host 的 Floor/Planet/Camera/Misc 等 setter、粒子租约、文字/星球等每个 API 未逐项做游戏截图。
- 默认 coast 下文字仍会被噪声扭动；`shape=Mask + invert` 在默认大 coast 下与普通形状一样会有
  扭曲，低 coast 下验证了无横条。
- Stencil/重建 bundle 未编译、未渲染；这是 `BLOCKED: Unity license (exit 198)`，不是通过。

### 5. 以后怎么管项目（最多 5 条）

1. **日常加效果只改 `.event`**。需要新游戏能力才改 Host；Core/Contracts 除非修存储/信任等底座缺陷，
   否则不要为新特效改。
2. **绝不新增 Core 业务词、不为新对象把业务塞回 Core**。提交前必跑 purity 门禁、ABI 门禁、无头
   97 项测试、Python 17 项测试；新能力补 Host-only 的适配与测试。
3. **事件包只带自己的 runtime DLL，不带 Host/Core/Contracts**；Host 由 Core ZIP 统一发布。
   事件版本用包版本管理；不改旧 manifest 的必填字段或 ABI。
4. **每次改 Host 或 NoiseField/Shader，必须跑隔离实机并读图**。禁止只看编译通过就宣布视觉完成；
   许可证未激活前，所有 Stencil 项一律标 BLOCKED。
5. **发布顺序**：先在隔离副本验证所有门禁 → 备份真实 Mods → 只替换 PEV.Core 包（保留
   trusted-modules.json）→ 打新 tag/Release；不要动旧 tag/Release，不要自动批准新 DLL 信任。

---

## 详细证据摘要

- 架构规范：[LTS-SPEC.md](<E:\Project\ADOFAI-Custom-Events\docs\LTS-SPEC.md>)
- 反编译/存储门禁：[V2.2-HOST-AUDIT.md](<E:\Project\ADOFAI-Custom-Events\docs\V2.2-HOST-AUDIT.md>)
- Host/加载边界：[PEV.Host.ADOFAI README](<E:\Project\ADOFAI-Custom-Events\src\PEV.Host.ADOFAI\README.md>)
- 实机截图/alpha：[v3-noise-mask 证据](<E:\Project\ADOFAI-Custom-Events\docs\evidence\v3-noise-mask\README.md>)

3.0.0 发行目录：`dist/release-3.0.0/`（含 `PEV.Core-3.0.0.zip`、7 个官方 `.event`、
`PEV.Studio-3.0.0.zip`、`SHA256SUMS.txt`）。Core ZIP 内含 `PEV.Core.dll`、`PEV.Contracts.dll`、
Jint/Acornima、`PEV.Host.ADOFAI.dll` 与 XML；事件 ZIP 的 runtime 只含各自的模块 DLL。
