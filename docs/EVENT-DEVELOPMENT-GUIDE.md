# PEV 3.0.0 开发指南：`.event` 协议 v2

> **历史开发指南（2027-01-02）**：本文是 pev2 时代内容，仍把装饰写成只用 AddDecoration、把 decorationImage/maskingTarget 当作内核隐藏载体；这些已不符合 pev3/四类载体。当前唯一开发者契约是 [TRANSLATOR-CONTRACT.md](./TRANSLATOR-CONTRACT.md)。


> 事件的图标、参数、运行逻辑与专属面板由包提供。需要脱离事件独立保存和运行的数据，见[平级对象模块](./LTS-DECISION.md#4-以后加非事件对象只留三个接点)。

---

## 一、两档开发模式选择

| 档位 | 适用场景 | 打包内容 | 安全体验 |
|---|---|---|---|
| **轻量档（`tier: "script"`）** | 镜头特效、原版事件编排、简单叠加图形、音频频谱响应 | `manifest.json` + `script/main.js` + 可选图标/资源 | 零编译、几 KB、**玩家打开陌生谱面零弹窗静默运行** |
| **原生档（`tier: "native"`）** | 自定义面板、原生渲染或其他宿主 API | `manifest.json` + `runtime/<Name>.Module.dll` + 可选资源 | 执行前校验指纹和本机授权；获准后与游戏同进程。 |

---

## 二、统一铁律（所有 `.event` 必须遵守）

1. **事件载体**：`kind: "action"` 随砖放置，保存为特殊 `EditorComment`；`kind: "decoration"` 使用原生 `AddDecoration`，可拖动、旋转、缩放和多选。注释中的完整保留格式如需按正文存储，请写 `\@PEV2 `。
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
  "preferredSlot": 3,
  "capabilities": { "required": ["storage.v2"], "optional": [] },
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

打包器校验声明、路径、保留字段与程序集。原生授权指纹 `sha256` 和整包内容指纹 `contentSha256V1` 用途不同。不要仅因同名同版本就覆盖旧谱锁定的包。

## 五、宿主约定与素材

- `preferredSlot` 为分类内从 1 开始的槽号。原版按钮优先；撞位按包 ID、事件 ID 顺延。包未声明时追加。
- 根级 `capabilities.required` 不满足时不激活；`optional` 仅作声明。可选服务在原生模块中还应查 `ICoreServices.HasCapability`。脚本只使用 `pev.*`，可声明的必需能力限宿主支持的 `storage.*`、`runtime.stable-floor-order`。
- 外部文件用 `File` 或指定 `fileKind` 的字段声明。原生包可实现 `IExportAssetProvider`。导出时提供器可能运行在临时、只读的上下文中，须能处理禁用记录、仅子谱引用的包以及没有预览/运行会话的情况。返回空列表表示没有资产，收集失败必须报错。
- 已发布的 2.0.0 调色包把 LUT 路径当作普通文字。使用该旧包时，把独立的[随谱附加文件](../examples/ChartAttachment.event)放在引用谱旁，在该谱添加一个动作并将 `path` 填为谱目录下的相对路径；多个文件分别声明。新版调色包已提供清单。核心不会猜测普通字符串是否为文件。

```powershell
python -B tools/pack_event.py examples/ChartAttachment.event dist/ChartAttachment.event
```
