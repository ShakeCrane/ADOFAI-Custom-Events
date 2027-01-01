# NoiseField 3.0 隔离实机证据（旧 Stencil 构建；历史，已被后续证据取代）

> **2027-01-01：** 本目录对应旧 Stencil 实现（`1a38a20` 时代），不代表当前 `19b53b3` 之后的
> 原生遮罩合成实现。当前候选的新证据在 [../2027-01-02-current/README.md](../2027-01-02-current/README.md)。

全部 PNG 未修改，来自 `tests/PEV.NoiseProbe` 在一次性 `%TEMP%\PEV-Probe-*` 荒岛游戏副本中通过
`Camera.Render()` 写入 RT 后 `ReadPixels`。测试使用 **3.0.0 正式构建** 的
`PEV.Core-3.0.0.zip`（内含唯一 Host）与 `NoiseField.event`（runtime 不含 Host/Core/Contracts），
并在隔离副本的 `trusted-modules.json` 中只写入该模块的测试信任 SHA；真实 `Mods\` 与玩家谱面未动。

**bundle 已由本机 Unity 6000.3.25f1 真实重建**（`tools/build_noise_shader_bundle.py`，exit 0），
覆盖 `src/Events/NoiseField.event/assets/noise-field.bundle`；新 bundle 含 Stencil 属性和
`NoiseFieldCoverage.compute` 的 bit 3 (8u) 圆形核。`BundleSupportsCircleBit` 已切为 true。

| 文件 | 场景 |
|---|---|
| `star-target.png` | 原生 AddDecoration 自带透明底白星（tag=`shape_star`）单独显示 |
| `star-normal.png` | NoiseField `shape=Mask, maskTag=shape_star` 默认 coast；仅篡改用户标签以外的存储 |
| `star-normal-flat.png` | 低扰动（coastWidth=0.05）对照：确认轮廓数据完好 |
| `star-invert-flat.png` | `invert=true` 低扰动：反色条带无横条孔洞 |
| `star-alpha-96x91.png` | 反射读到的实际 alpha 栅格（裁切后 96×91） |
| `text-target.png` | 原生 AddText `PEV`（实机 `rect=960×540,font=100`） |
| `text-normal-flat.png` | 低扰动下 `PEV` 字形可辨；默认 coast 仍按设计扭动细笔画 |
| `text-alpha-96x47.png` | 实际 alpha 栅格（裁切后 96×47） |
| `star-mask-inside.png` | 原生圆形 SpriteMask + `maskingType=VisibleInsideMask`；噪域仅在该圆形内可见 |
| `star-mask-outside.png` | `maskingType=VisibleOutsideMask`；圆形区域内不显示噪域，外圈可见 |
| `text-mask-inside.png` | 文字形状 + 圆形 SpriteMask 硬裁剪（圆形外不显示） |
| `report-*.txt` | 对应场景的实机报告（记录 `nf_decorationImage`、`nf_maskingType`、原生 mask 排序范围等） |

## 已修复并验证

1. **invert 横条**：旧实现所有条带都加 `+0.35px` 双向 bleed，`BuildSources` 的反色 byte 被推
   出 `23..30` 合法带；inverted 改负 bleed 后 `star-invert-flat.png` 无横条。
2. **AddText 960×540 被缩成 64×36**：现在先在 1024 上限内按原始 960×540 捕获，按 alpha 墨迹
   bbox 裁切到 96×47，再把裁切 UV 映回目标四角；`text-alpha-96x47.png` 肉眼可读。
3. **原生遮罩**：NoiseField 实时行 `decorationImage=""`，不写假路径；`maskingType`、`maskingTarget`
   已从 `hideNative` 放开，Inspector 可编辑。原生 SpriteMask 与我们的材质 `_StencilComp`
   （Equal=3 / NotEqual=6，Ref=1）配合，实机截图见上。
4. **未放开 `blendMode`**：自有 GPU 层没有实现全部原生 blend 语义，因此 `hideNative` 仍保留它，
   不假装生效。`MaskingType.Mask` 在 r150 是承载 Sprite 的单个 SpriteMask 轮廓，动态 compute
   场不能充当 mask 源（已写入 LTS-SPEC），不假称支持。
5. **标签隐私**：报告里 `nf_decorationTag=<i>(无标签)</i>`、`nf_gameObject=` 且 `nf_tag_after_set=`；
   实机行 `nf_tag_after_set` 无 `pev3:`。核心在保存时才在序列化 `tag` 末尾加令牌。

未验证/边界：默认大 coastWidth 对细文字的扭曲是 NoiseField 噪声算法本身（不是缩放错误）；
本证据不声称 `blendMode`、GrabPass 或 `MaskingType.Mask` 动态轮廓已支持。
