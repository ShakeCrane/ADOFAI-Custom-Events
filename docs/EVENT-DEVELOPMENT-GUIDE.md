# PEV 2.0 `.event` 开发指南

> `PEV.Core 2.0` 是一张不含任何具体功能的纯净微内核。所有玩法、特效、视频、调色、自定义面板控件都完全封装在各自独立的 `.event` 单文件中，随谱面目录分发，严禁包间依赖。

---

## 一、两档开发模式选择

| 档位 | 适用场景 | 打包内容 | 安全体验 |
|---|---|---|---|
| **轻量档（`tier: "script"`）** | 镜头特效、原版事件编排、简单叠加图形、音频频谱响应 | `manifest.json` + `script/main.js` + 可选图标/资源 | 零编译、几 KB、**玩家打开陌生谱面零弹窗静默运行** |
| **原生档（`tier: "native"`）** | GPU ComputeShader、自定义编辑器控件（曲线/色轮）、视频解码、物理引擎等任意极限扩展 | `manifest.json` + `runtime/<Name>.Module.dll` + Shader Bundle / 私有资产 | 首次遇到新 SHA-256 指纹时询问一次并永久记住，同意后**不设能力上限** |

---

## 二、统一铁律（所有 `.event` 必须遵守）

1. **对象即原生装饰**：任何在场景中放置的可视对象（`kind: "decoration"`）一律寄生为原生 `AddDecoration`，自动享受拖动、旋转、缩放、层级、`MoveDecorations`、多选复制与 Undo/Redo。
2. **默认标签永远为空**：禁止在 `tag` 中写入内部标识；内部载体字段（`decorationImage`、`maskingTarget`）由内核强制隐藏，用户面板保持洁净。
3. **严格单包自包含**：每个 `.event` 必须完全独立，只从自身 ZIP 内或当前谱面目录读取素材，不得依赖其它 `.event`。
4. **时间可逆（倒带安全）**：必须实现 `onRewind` / `OnRewind`，倒带或重开时彻底清除临时视觉、音频与覆写状态。

---

## 三、快速上手：轻量档（JSON + JS）

目录结构：
```text
MyFx.event/
├── manifest.json
├── icon.png
└── script/main.js
```

`manifest.json`：
```json
{
  "schema": 2,
  "packageId": "author.my-fx",
  "id": "author.my-fx",
  "version": "1.0.0",
  "kind": "action",
  "category": "VisualFx",
  "icon": "icon.png",
  "name": { "en": "My FX", "zh-CN": "我的特效" },
  "runtime": { "tier": "script", "script": "script/main.js" },
  "params": [
    { "name": "power", "type": "Float", "default": 1.0, "min": 0, "max": 5, "label": { "en": "Power", "zh-CN": "强度" } }
  ]
}
```

`script/main.js` 可直接调用内核提供的 `pev.*` 通用原语：
- `pev.clock()` / `pev.chart.*` / `pev.audio.spectrum(64)`
- `pev.camera.setDelta(dx, dy, rotDeg, zoomMul)` / `pev.camera.clearDelta()`
- `pev.native.trigger(eventType, floor, props)` / `pev.native.emitCompile(floor, eventType, props)`
- `pev.overlay.setBox(key, opts)` / `pev.decoration.setShader(uid, bundle, shader, uniforms)`

---

## 四、快速上手：原生档（C# `IPevEventModule`）

1. 新建 `net48` 类库，引用 `PEV.Contracts.dll` 与所需 Unity 模块，将输出路径设为 `runtime/`；
2. 可选导入内核外的开源辅助库 `src/PEV.EventSDK/PEV.EventSDK.props`（按需编入曲线烘焙、`.cube` LUT 解析、IMGUI 曲线/色轮控件或全屏 Quad 辅助，不产生额外 DLL 冲突）；
3. 实现 `PEV.Contracts.Lifecycle.IPevEventModule`：
   - `Initialize(IPackageContext package, ICoreServices core)`
   - `CreateRuntime(IRuntimeSession session)` → 接入 7 大接触面（`core.Game` / `core.DecorationVisuals` / `core.CameraPasses` / `core.CameraArbitrator` / `core.Audio` / `core.Overlays` / `core.Controls`）
   - `CreateEditorPreview(IEditorHost editor)` → 编辑器实时预览
   - `CreateInspectorWidget(IEditorHost editor)` → 自定义面板控件（修改参数务必包在 `using (editor.BeginTransaction())` 中以自动接入 `Ctrl+Z` / `Ctrl+Y`）
4. 使用打包器校验并打包为单文件 `.event`：

```powershell
python tools/pack_event.py src/Events/MyNative.event out/MyNative.event
```

打包器会自动校验 `schema: 2`、空默认标签、程序集完整性，并输出该包的 64 位 SHA-256 指纹。
