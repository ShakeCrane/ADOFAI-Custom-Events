# NoiseField `shape=Mask` 隔离实机证据

全部 PNG 由 `tests/PEV.NoiseProbe` 在一次性 `%TEMP%\PEV-Probe-*` 游戏副本中通过
`Camera.Render()` 写入 RT 后 `ReadPixels` 得到；原始 PNG bytes 未修改。测试使用
`dist/release-2.1.0/PEV.Core-2.1.0.zip`、本次 3.0 分支之前修复的 NoiseField 模块包和
`tests/PEV.NoiseProbe/star.png`（透明底五角星）；`PEV.NoiseProbe` 只写入
`PEV_NOISE_PROBE_DIR`，没有改动真实 `Mods/` 或玩家谱面。

| 文件 | 场景 |
|---|---|
| `star-target.png` | 原生 AddDecoration（五角星 PNG，tag=`shape_star`）单独显示 |
| `star-normal.png` | `shape=Mask, maskTag=shape_star, invert=false`，默认 coast 风格 |
| `star-normal-flat.png` | 同上，`coastWidth=0.05, outlineWidth=0.01, animationSpeed=0`，验证轮廓数据本身 |
| `star-invert.png` | 同上 `invert=true`，默认 coast 风格 |
| `star-invert-flat.png` | 同上 `invert=true` 且低扰动，验证不再出现重叠反向 byte 导致的横条孔洞 |
| `star-alpha-96x91.png` | 探针从 NoiseField 预览驱动中反射读出的实际 alpha 栅格（裁切后 96×91） |
| `text-target.png` | 原生 AddText，文字 `PEV`，tag=`shape_text`（实机确认 `rect=960×540, fontSize=100`） |
| `text-normal.png` | `shape=Mask, maskTag=shape_text, invert=false`，默认 coast 风格 |
| `text-normal-flat.png` | 同上，低 coast 扰动；用于确认文字轮廓不再是 64×36 色块 |
| `text-alpha-96x47.png` | 实际 alpha 栅格（裁切后 96×47） |

修复点：

1. **invert 条纹**：旧代码对所有扫描条带都加 `+0.35 px` 双向 bleed。`BuildSources` 对
   inverted 区域按 `addR8` 累计 0.1，两个重叠条带会把 inverse byte 推出 r150 的 `23..30`
   合法带，`ComposeSources` 因此把周围切成横条孔洞。现在 inverted 使用极小的负 bleed
   (`-0.04 px`)，normal 保留正向 bleed 闭合接缝。`star-invert-flat.png` 与
   `star-normal-flat.png` 的实心星形一致（无横条）。
2. **AddText 960×540 被缩成 64×36**：现在先在最高 1024 的原始尺寸捕获整个 960×540
   UGUI 文本画布，按 alpha 边界裁切到墨迹框，再以双线性重采样把**墨迹裁切框**缩到最长
   96 边，并把 uv 裁切矩形映射回目标的真实四角。实机 alpha 栅格为 96×47，肉眼可读为
   `PEV`（`text-alpha-96x47.png`），低扰动画面中文字轮廓可辨。默认 coastWidth=0.5
   仍会按 NoiseField 的流动算法扭曲细笔画；要得到清晰文字轮廓请使用较小 coastWidth，
   这不是再缩放画布。

未验证 / 边界：以上是修复开发中输入隔离探针的观察，最终 3.0 架构发布前还会以正式
打包文件重跑并更新结果；`Stencil`/Unity bundle 重建仍受 `exit 198` 阻塞，与本形状
遮罩（GPU BuildSources 条带）无关。
