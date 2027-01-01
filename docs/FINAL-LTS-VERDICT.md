# PEV 3.0 最终技术裁决（FINAL LTS VERDICT）

> **WITHDRAWN / 已撤回（2027-01-01）**：本文件的“无条件 GO”已撤回。2026-12-31 的 `v3.0.0`
> Release 与相关标签已撤销，`3.0.0` 留作下次真正满足契约的正式版。当前唯一开发者契约是
> [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md)；本文件仅作历史实现快照。独立审计与
> 未闭合问题见 [THIRD-PARTY-AUDIT-2027-01-01.md](./THIRD-PARTY-AUDIT-2027-01-01.md)。

## 第一页：给项目主创的大白话结论

### 1. 结论：**GO（无条件）**

**3.0 可以正式封板。** 上一轮的 P0/阻塞项全部闭合：

- **存储已经换成你拍板的统一 `pev3:` 标签载体**：全部四类对象（`AddDecoration` / `AddParticle` /
  `AddText` / `AddObject`）的载荷都放 `tag` 末尾的 `pev3:<Base64Url>`；`maskingTarget` 和
  `decorationImage` 已经完全归还玩家。旧 `pev2:` + `pev/<id>` 谱面只读兼容，保存时自动迁走并
  清空旧占位；真实图片路径和玩家 `maskingTarget` 一律不碰。
- **Unity 许可证已经激活**：本机 Unity `6000.3.25f1` 批处理构建 shader bundle **exit 0**，新
  `noise-field.bundle` 已替换进 `src/Events/NoiseField.event/assets/`（SHA-256
  `A30468D036EDF3C9328339CFEAF269978DDA50B30E1B2A1EEEC8A9E7A71212C2`）。Stencil 硬裁剪和
  圆形 mask 已在隔离实机截图里确认；`NoiseField` 的 `maskingType`、`maskingTarget` 已放开，
  且 `BundleSupportsCircleBit` 切到新 bundle 的真实 bit 3 (8u) 圆形核。
- **旧谱兼容没有牺牲**：7 个官方事件 manifest 的 `version` **保持 2.0.0**（正式发行目录仍是
  3.0.0）；所有已发布 2.0/2.1 谱面里的 `v:2.0.0` 事件数据原地升级，不需要重写版本号或迁移插件。
  我实际用最终 `PEV.Core-3.0.0.zip` 跑了 `test_game51`，结果 **PASS**。
- **自动门禁全绿，零 P0**：Core 105/105、Python 17/17、ABI 497 entries、Studio 69/69，所有默认
  构建 0 警告 0 错误；NoiseField 的 9 个隔离实机场景全部 DONE，截图已真实读图。

**因此这一轮执行正式流程**：`arch/final-lts` 合并回 `main`、push、打 `v3.0.0`（以及 `lts-3.0.0`）
并发布 Latest GitHub Release。旧 tag（`v2.1.0`、`events-v2.1.0`、`studio-v2.1.0`、`lts-2.1.0`）
和旧 prerelease `v3.0.0-rc.1` 一律保留，不改不删。只有全部门禁通过后才备份并更新正式 `Mods\`；
备份完整保留 `trusted-modules.json`，不自动信任任何新 DLL。旧版 3.0.0-rc.1 的 manifest 版本曾
误升到 3.0.0，**请使用正式 v3.0.0 包**；rc.1 只是预览，已被本正式版取代。

### 2. 最终架构（未变）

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

- **永久稳定**：`PEV.Contracts` 497 项 ABI、manifest schema 2、UID/存储语义；
  3.0 的公开存储格式是 `pev3:`（旧 `pev2:` 只读永久保留）。
- **随游戏更新只改 Host**：字段映射、私有访问、补丁全部在 `PEV.Host.ADOFAI`。
- **不穷举未来 API**：每个原生 view 有 `Native` 逃生口；新能力只追加 Host 接口，Core/Contracts
  不动；旧事件二进制不需要跟随 Host 新增能力重编译。

### 3. 每个痛点的最终状态

| 痛点 | 最终状态 |
|---|---|
| Core 里“半套游戏包装” | **解决**：10 个 Bridge/Output 实现文件已在 Host；Core 只留 `HostRuntimeGateway` 转发。 |
| `maskingTarget` 被 `pev2:` 抢占 | **解决**：新载体在 `tag` 末尾；`maskingTarget` 100% 玩家字段。 |
| `decorationImage` 被 `pev/<id>` 抢占 | **解决**：新对象不再写虚拟路径；内部资源事件（NoiseField）留空；真实路径自由往返。 |
| 技术令牌暴露 UI / 标签 | **解决**：实时行只保留用户标签，Inspector、列表、`decorationTag`、`gameObject.name`、tags/filter、`IParamSnapshot.Tag` 全看不到令牌；保存时才在编码行拼回。用户编辑或清空标签不丢载荷。 |
| 旧谱兼容与迁移 | **解决**：旧 `pev2:` + 图片标记只读；保存自动迁 `pev3:`，清空旧占位（仅精确匹配），不碰真实图/玩家 `maskingTarget`；manifest version 保持 2.0.0。 |
| NoiseField 轮廓反转横条 | **已修实机验证**：inverted 负 bleed，`star-invert-flat.png` 无横条。 |
| AddText 960×540 糊成 64×36 | **已修实机验证**：按 960×540 原尺寸捕获、alpha bbox 裁切、96×47 重采样，`PEV` 可辨。 |
| Unity 许可证 `exit 198` | **已解除**：本机 Unity 6000.3.25f1 exit 0 重建 bundle；Stencil 纳入最终资产。 |
| 原生遮罩/Stencil | **已实测**：`maskingType` / `maskingTarget` 可编辑；圆形原生 SpriteMask 下 `VisibleInsideMask`/`VisibleOutsideMask` 对星形与文字形状都真实硬裁剪（截图与报告见证据目录）。 |
| 圆形核 | **已实测**：新 bundle 从当前 compute 构建，含 bit 3 `8u`；`BundleSupportsCircleBit=true`，`Circle` 形状稳定。 |
| `blendMode` | **仍隐藏**：自有 GPU 层未实现原生全部 blend 语义，NoiseField `hideNative` 只保留 `["blendMode"]`，不假放开。 |
| `MaskingType.Mask` 复杂用法 | **明确限制**：r150 的 Mask 是承载 Sprite 的单个 SpriteMask 轮廓，动态 compute 场不能当 mask 源；文档明确说明，不假称支持。 |

### 4. 验证到底做了哪些（真实证据）

- **反编译复核**（ilspycmd 11.3.0.10298，本机 Assembly-CSharp）：`LevelEvent.Encode` 只迭代
  `info.propertiesInfo` 的 keys；`scrDecoration.Setup` 用 `tag.Split(' ')` 建 tags，并同步
  `decorationTag`、`gameObject.name`；`PropertyControl_Text` 在 onEndEdit 直接写
  `selectedEvent["tag"]`；`LevelData.EncodeToDictionary` 顺序写 `decorations`；`LevelEvent.Copy`/
  `LevelData.Copy` 带走整行 `tag`。因此把**实时** `tag` 保持纯净、只在 `EncodeToDictionary` 输出
  行追加令牌，能从源头满足所有 UI 读取点，无需逐个修补 UI。旧 `CopyDecoration` 不复制
  EditorComment 的风险由“对象载荷进 tag”彻底避开。
- **自动/无头**：Core **105 pass / 0 fail**（旧 97 + 新增 8 组 pev3 硬回归）；Python
  `test_v2_suite.py` **17 tests OK**；Contracts ABI **497 entries OK**；Studio **69 pass / 0 fail**
  （ADOFAI_GAME_DIR 已设置，0 跳过）；Core/Host/7 事件/Studio 全 0 warnings, 0 errors。
- **隔离实机 `test_game51`**：最终 `PEV.Core-3.0.0.zip` + 全部旧 2.0 包，**PASS**；回归涵盖
  vanilla→core→save→world→create→absent→restore 与导出解压重开。
- **隔离实机 NoiseProbe（3.0 最终包，9 场景）**：`star-target`、`star-normal`、`star-normal-flat`、
  `star-invert-flat`、`text-target`、`text-normal-flat`、`star-mask-inside`、`star-mask-outside`、
  `text-mask-inside` 全部 DONE。截图已读：星形、反色无横条、文字可辨、圆形 mask 内/外裁切成立。
  报告里 `nf_decorationImage=` 为空、`nf_tag_after_set=` 无 `pev3:`、`nf_decorationTag=<i>(无标签)</i>`；
  `mask_spriteMask enabled=True ... front=Default:2 back=Default:1` 与 `nf_native_layer=Default:1` 相符。
- **打包门禁**：`PEV.Core-3.0.0.zip` 只含**唯一一份** `PEV.Host.ADOFAI.dll`；所有 `.event` 的
  runtime 只含各自模块 DLL，不含 Host/Core/Contracts。`SHA256SUMS.txt` 已生成并上传。
- **清理**：一次性 `%TEMP%\PEV-Probe-*`、`pev-v3-final-*` 全部删除，无残留游戏进程；正式 Mods
  的备份在 `%TEMP%\pev-mods-backup-<时间戳>`。

### 5. 以后就按这 5 条管理项目

1. **加效果优先只改 `.event`**；需要新游戏能力才追加 Host 接口，禁止为特效向 Core/Contracts 塞业务。
2. **存储格式永久冻结**：`pev3:<Base64Url>` 在 `tag` 末尾；不得回到占用 `maskingTarget`/
   `decorationImage` 的旧方案；旧 `pev2:` 只读兼容与自动迁移代码永久保留。
3. **实时 `tag` 只给用户看**；只在编码输出行拼 `pev3:` 令牌。UI 任何地方出现令牌都是 P0。
4. **不能只编译就宣称视觉完成**：改 Host 或 NoiseField/Shader 必须在隔离副本跑实机并读图；
   未真实接通的原生参数必须继续隐藏（当前只有 `blendMode` 与 `MaskingType.Mask` 的限制）。
5. **发布**：先全门禁 → 备份正式 Mods（含 `trusted-modules.json`）→ 只替换 PEV.Core/PEV.Studio →
   新 tag/Release；不删除旧 tag/Release，不自动信任新 DLL。

---

## 详细证据

- 规范：[LTS-SPEC.md](<E:\Project\ADOFAI-Custom-Events\docs\LTS-SPEC.md>)
- 历史存储反编译：[V2.2-HOST-AUDIT.md](<E:\Project\ADOFAI-Custom-Events\docs\V2.2-HOST-AUDIT.md>)
- 实机截图与报告：[v3-noise-mask](<E:\Project\ADOFAI-Custom-Events\docs\evidence\v3-noise-mask\README.md>)
- Host 说明：[PEV.Host.ADOFAI README](<E:\Project\ADOFAI-Custom-Events\src\PEV.Host.ADOFAI\README.md>)

3.0.0 发行目录：`dist/release-3.0.0/`。文件 SHA-256 见其中 `SHA256SUMS.txt`。
