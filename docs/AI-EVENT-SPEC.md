# ADOFAI Custom Events (PEV 2.1.0 LTS) — Complete AI & MCP Authoring Specification

> **Canonical Single Source of Truth** — generated directly from `studio/shared/spec.ts` and mechanically verified against frozen `PEV.Core 2.1.0` & `PEV.Contracts` ABI v2.
> Feed this document to any AI coding assistant, or connect your AI client to the `pev-studio` MCP server (`Mods/PEV.Studio/studio/server/mcp.mjs`) to create, validate, simulate, and pack `.event` packages end-to-end.

## Table of Contents
1. [PEV 2.1.0 LTS Architecture, Iron Rules & Intent Decision Matrix](#section-1-overview)
2. [PEV Schema 2 manifest.json Specification](#section-2-manifest)
3. [PEV 2.1.0 JavaScript Sandbox API (pev.*)](#section-3-script-api)
4. [PEV 2.1.0 Native C# PEV.Contracts Reference](#section-4-native-contracts)
5. [PEV Studio 2.1.0 MCP & Visual Graph Workflow](#section-5-studio-workflow)
6. [PEV 2.1.0 Copy-Ready Templates & Top 14 Pitfalls](#section-6-cookbook)

---
<a id="section-1-overview"></a>

# PEV 2.1.0 LTS + PEV Studio — Architecture & Intent Alignment Guide

PEV.Core `2.1.0` (Contract ABI v2, Manifest Schema 2) is a **frozen, feature-agnostic micro-core** for *A Dance of Fire and Ice* (ADOFAI). All custom event logic, parameters, icons, shaders, and UI live strictly inside self-contained `.event` ZIP packages.

## 1. The 6 Iron Rules (Non-Negotiable for Every `.event`)

1. **Choose the lightest tier that satisfies the user's intent**:
   - Prefer `tier: "script"` (Jint JS sandbox) whenever possible — it runs **immediately with zero trust prompt** for any player opening a chart.
   - Use `tier: "native"` or `tier: "hybrid"` (C# `.NET Framework 4.8` DLL) only when the effect truly requires `ICameraPassHost`, ComputeShaders, custom meshes/RenderTextures, `IGameSignals`, `IJudgmentInterceptor`, `IAudioHost` channels/ducking, `IPlanetQuery`, `IInspectorWidget`, `IExportAssetProvider`, or `IPackageMigrator`.
2. **Respect native ADOFAI carriers**:
   - `kind: "action"` lives on a tile (persisted via lossless `EditorComment` `pev2:` carrier).
   - `kind: "decoration"` IS a real native `AddDecoration` row (persisted via `decorationImage: "pev/<id>"` + `maskingTarget: "pev2:..."`), inheriting native dragging, scaling, rotation, `MoveDecorations`, `pivotOffset`, multi-select, copy/paste, and Undo/Redo.
   - **Never put internal IDs or metadata into `tag`**. `decoration.defaultTag` MUST be `""` (or omitted).
3. **Prefer native inspector controls over custom UI**:
   - Use native `Choice`, `Float`, `Int`, `Bool`, `Color`, `Tile`, `Vector2`, `FloatPair`, `Enum:Ease`, `File`, `Note` parameters so the inspector looks 100% native to ADOFAI.
   - For `kind: "decoration"`, follow the **`scale = [100, 100]` = 1×1 ADOFAI tile (`tileSize × tileSize`, 1.5×1.5 world units on standard Long tiles)** convention and sync a transparent carrier sprite if you draw custom geometry.
4. **Strict single-package self-containment**:
   - A `.event` package reads only from its own ZIP archive (`IVirtualAssets`) or explicitly declared chart-relative files (`File` param / `IExportAssetProvider`). Never depend on another `.event` package.
5. **Time-reversibility & clean resource ownership**:
   - Every visual, audio, camera, control, signal, and judgment effect MUST cleanly reset in `onRewind`/`OnRewind` and `onDispose`/`Dispose`.
   - Never fire one-shot bursts (like `pev.native.trigger("Flash", ...)`) when `ctx.isStartReplay` is `true`.
   - Native modules MUST pass `session.ResourceOwnerId` (or `editor.ResourceOwnerId`) — never raw `package.PackageId` — when registering passes, audio, signals, judgments, overlays, or controls.
6. **Never touch frozen core**:
   - Never assume changes to `PEV.Core` or `PEV.Contracts`. Always gate optional host features with `core.HasCapability(...)` and put editor-only capabilities (`editor.*`, `export.*`) in `capabilities.optional`, NOT `capabilities.required`.

## 2. Intent-to-Architecture Decision Matrix

| User Intent | Tier | Kind | Primary APIs | Reference |
|---|---|---|---|---|
| Camera shake, zoom punch, sway, beat-synced camera motion | `script` | `action` | pev.camera.setDelta / clearDelta, pev.chart.beatsToSeconds, pev.chart.resolveTargetFloor | ScreenShake.event / CameraWarp.event / template: "shake" |
| Simple HUD bars, flash bands, vignette rectangles, audio-reactive spectrum bars | `script` | `action` | pev.overlay.setBox / clearBox (<=64 boxes), pev.audio.spectrum(64..512), pev.native.trigger("Flash") | Pulse.event / template: "pulse" or "spectrum" |
| Gameplay rule tweaks (zoom override, judge window scale, no-fail, input lock, HUD hide, hitsound/music mute) | `script` | `action` | pev.controls.set(key, value, priority) / get / clear | template: "showcase" (script/main.js) |
| Compile-time native Flash / Bloom / SetConditionalEvents orchestration | `script` | `action` | onCompile + pev.native.emitCompile(floor, "Flash"|"Bloom"|"SetConditionalEvents", props) | template: "showcase" (script/main.js) |
| Custom shader attached to an existing decoration (without custom C# render passes) | `script` | `decoration` | pev.decoration.setShader(uid, bundlePath, shaderName, uniforms) + AssetBundle in package | template: "showcase" (script/main.js) |
| Full-screen post-processing (color grading, LUT, blur, chromatic aberration, CRT, glitch, custom render passes) | `native` | `action` | ICameraPassHost.RegisterPass (BeforePost/AfterPost/Overlay) + AssetBundle shader + optional IExportAssetProvider | ColorGrading.event |
| Draggable/scalable world-space visual object inheriting MoveDecorations (lensing, noise field, video plane, custom mesh/particles) | `native` | `decoration` | IDecorationVisualHost.TryGetVisual(uid), NativeRenderer.transform, 100%=1x1 tile transparent carrier sprite sync | NoiseField.event / BlackHole.event / Video.event |
| Planet-reactive mechanics, custom judgment scoring/override, real-time hit/miss/beat signals, custom audio stems or song ducking | `native` | `action` | IGameSignals.Subscribe(ownerId, ...), IJudgmentInterceptor.Register(ownerId, ...), IPlanetQuery, IAudioHost.CreateChannel / RequestSongDuck | template: "showcase" (native/Showcase.cs) |
| Custom editor inspector tool (color wheel, curve editor, multi-instance generator) with Undo/Redo | `native` | `action` | IInspectorWidget (MountUnityUi / OnDrawOverlayGui) + IEditorHost.BeginTransaction + IParamMutation.TrySet | ColorGrading.event / template: "showcase" |
| Paired world object + timeline state controller (e.g. spawn area + trigger state/phase transitions by tag) | `native` | `multi-event` | manifest.events[] containing one kind:"decoration" + one kind:"action" targeting tag | NoiseField.event (pev.noise-field + pev.noise-field-state) |

## 3. Official Sealed Example Packages (`import_package` References)

| Example Archive | Tier | Events | What It Demonstrates |
|---|---|---|---|
| `CameraWarp.event` | `script` | `pev.camera-warp` (action) | Zero-prompt script combining additive camera zoom/rotation delta with native Flash easing and isStartReplay guard. |
| `ScreenShake.event` | `script` | `pev.screen-shake` (action) | Zero-prompt script using Tile parameter + resolveTargetFloor + target-tile BPM beatsToSeconds for speed-change-safe camera shake. |
| `Pulse.event` | `script` | `pev.pulse` (action) | Zero-prompt script driving bounded pev.overlay.setBox/clearBox animated envelopes with clean lifecycle recycling. |
| `ColorGrading.event` | `native` | `pev.color-grading` (action) | Full-screen AfterPost camera pass (ICameraPassHost), .cube LUT + curve baking, IExportAssetProvider, and single-transaction IMGUI IInspectorWidget. |
| `BlackHole.event` | `native` | `pev.black-hole` (decoration) | Native decoration carrier with per-depth GrabPass gravitational lensing shader, exact 4-corner unclipped viewport projection, and native MoveDecorations compatibility. |
| `NoiseField.event` | `native` | `pev.noise-field` (decoration), `pev.noise-field-state` (action) | Multi-event package (decoration + state-changer action), ComputeShader pipeline, planet contact ripples (IPlanetQuery), 9-direction Choice anchor, SortingGroup layering, and 100%=1x1 tile native sprite/gizmo sync. |
| `Video.event` | `native` | `pev.video` (decoration) | Native decoration hosting external chart-relative File(Video), FFmpeg frame decoding, IAudioHost managed audio channel sync, pivotOffset inheritance, and automatic export. |

## 4. All 14 Frozen Core Capabilities (`PEV.Core 2.1.0`)

| Capability ID | Script `required`? | Editor Only? | Meaning |
|---|---|---|---|
| `storage.v2` | Yes | No | Schema 2 manifests, pev2: carrier payloads, and pev.packages chart dependency locking. |
| `objects.v1` | No | No | Process-level non-event ChartObject document storage (ObjectModules.Register) for standalone UMM mods. |
| `storage.lossless-placeholder` | Yes | No | Missing/untrusted packages preserve raw parameters and original carrier bodies without data loss. |
| `storage.clipboard-cross-chart` | Yes | No | Cross-chart copy/paste retains event parameters and allocates fresh unique UIDs. |
| `trust.sha256-immutable` | No | No | Native runtime/*.dll bytes are fingerprinted with SHA-256 and require one-time user trust approval. |
| `control.arbitrator` | No | No | Priority-stacked gameplay/camera/audio/HUD control overrides (IControlArbitrator) with automatic rollback. |
| `judgment.interceptor` | No | No | Priority-ordered hit judgment observation and margin scaling/override (IJudgmentInterceptor). |
| `editor.structural-ops` | No | Yes (put in `optional`!) | Editor CRUD helpers (create/delete/move/duplicate/select/tag/enable) inside Undo/Redo transactions. |
| `editor.ugui-slot` | No | Yes (put in `optional`!) | Native UGUI inspector slot (IInspectorWidget.MountUnityUi) inside ADOFAI level event panel. |
| `export.asset-provider` | No | Yes (put in `optional`!) | Native IExportAssetProvider sidecar asset declaration during chart export. |
| `migration.v2` | No | No | Explicit version/parameter migration hook (IPackageMigrator) when package schemas evolve. |
| `runtime.hybrid` | No | No | Combined tier: "hybrid" packages running both Jint JS script and native C# IPevEventModule. |
| `runtime.stable-floor-order` | Yes | No | Deterministic same-floor event dispatch order matching chart order. |
| `camera.pass-stages` | No | No | Ordered camera OnRenderImage post-processing stages (BeforePost / AfterPost / Overlay). |

## 5. AI-to-User Intent Alignment Protocol

Before authoring code for an ambiguous user request, confirm these 4 high-impact decisions (or state your sensible defaults clearly):
1. **Carrier kind**: Timeline trigger on a tile (`action`) vs draggable/MoveDecorations-driven world object (`decoration`) vs paired decoration + state action?
2. **Tier & trust UX**: Can this be done with zero-prompt `script` (recommended default), or does it genuinely need `native` C# (one-time SHA-256 trust prompt)?
3. **Timing model**: Duration in **beats** (adapts to BPM changes via `beatsToSeconds`) or **seconds**? Should `angleOffset` or a `Tile` tempo reference be exposed?
4. **Behavior on rewind/pause & editor preview**: Should it preview live in the editor? How should overlapping triggers combine (replace, stack, or independent)?

---

<a id="section-2-manifest"></a>

# PEV Schema 2 — `manifest.json` Complete Specification

Every `.event` ZIP archive MUST contain a UTF-8 `manifest.json` at the archive root with `"schema": 2`, no duplicate JSON keys, and no `NaN`/`Infinity`.

## 1. Package-Level Fields

```json
{
  "schema": 2,
  "packageId": "author.my-pack",
  "version": "1.0.0",
  "name": { "en": "My Pack", "zh-CN": "我的事件包" },
  "icon": "icon.png",
  "capabilities": {
    "required": ["storage.v2", "runtime.stable-floor-order"],
    "optional": ["control.arbitrator", "camera.pass-stages"]
  },
  "runtime": {
    "tier": "script",
    "script": "script/main.js"
  },
  "settings": [
    { "name": "highQuality", "type": "Bool", "default": true, "label": { "en": "High Quality", "zh-CN": "高质量" } }
  ],
  "events": [ /* 1..4096 event definitions */ ]
}
```

- **Single-event shorthand**: If `events` is omitted/empty, the root object itself acts as the single event (must provide `id`, `kind`, `category`, `params`, etc.). Prefer explicit `events: [...]` for clarity and Studio compatibility.
- **`packageId`**: 1+ chars, cannot be `.`, `..`, contain `..`, whitespace, control chars, or `/ \ : * ? " < > |`.
- **`runtime.tier`**:
  - `"script"`: requires `runtime.script` (<= 4 MiB). Zero trust prompt.
  - `"native"`: requires `runtime.assembly` (must be `runtime/<Name>.dll`, <= 64 MiB) and `runtime.entryType` (full CLR type name implementing `IPevEventModule`).
  - `"hybrid"`: requires `runtime.script`, `runtime.assembly`, AND `runtime.entryType`. Declare `"runtime.hybrid"` in `capabilities.required`.
- **`capabilities`**:
  - `required` and `optional` arrays of unique capability IDs (case-insensitive, <= 128 total, each 1..128 chars).
  - **CRITICAL**: For `tier: "script"`, `capabilities.required` may ONLY contain `storage.*` or `runtime.stable-floor-order`.
  - **CRITICAL**: Never put `editor.*` or `export.*` in `capabilities.required` if the package must activate during gameplay! Put them in `capabilities.optional` and check `core.HasCapability(...)` at runtime.
- **`settings`**: Global per-package toggles rendered in UMM settings panel. **Only `type: "Bool"` is editable/supported** (read in native C# via `package.Settings.GetBool(name, fallback)`; scripts cannot read package settings).

## 2. Event Entry Fields

| Field | Type | Rules & Defaults |
|---|---|---|
| `id` | string | Required. Globally unique, not `"pev.missing"`, no whitespace, control chars, `/`, `\`, `:`. For `kind:"decoration"`, case-insensitive unique across package (carrier marker is `"pev/" + id`). |
| `kind` | `"action"` \| `"decoration"` | Default `"action"`. |
| `category` | string | One of: `Gameplay`, `TrackFx`, `DecorationFx`, `VisualFx`, `FxModifiers`, `Conveniences`, `Jank`. (`"Favorites"` is rejected and falls back to `VisualFx`.) |
| `name` | string \| locale map | Localized button/title text. Keys normalized: `en`/`English`, `zh-CN`/`zh`/`ChineseSimplified`, `zh-TW`/`ChineseTraditional`, `ja`/`Japanese`, `ko`/`Korean`. |
| `icon` | string | Optional package-relative PNG/image path (<= 8 MiB). Inherits package `icon` if omitted. |
| `preferredSlot` | int >= 1 | Optional 1-based slot hint within category (vanilla buttons take priority; collisions shift cleanly). |
| `allowFirstFloor` | bool | Default `true`. Set `false` to disallow placement on floor 0. |
| `script` | string | Optional per-event JS entry override for `script`/`hybrid` tiers (package `runtime.script` must still exist as default). |
| `groups` | array | Optional inspector tabs for `kind:"action"`: `[{ "name": "Basic", "icon": "Misc", "default": true, "label": { "en": "Basic", "zh-CN": "基础" } }]`. **Note**: Do NOT put custom `groups` on `kind:"decoration"` (ADOFAI AddDecoration uses its own native groups; unknown group names fall back to default group). |
| `decoration` | object | For `kind:"decoration"` only: `defaultColor` (6/8 hex), `defaultTag` (**MUST be `""` or omitted**), `listName` (locale map), `hideNative` (string array of native AddDecoration fields to hide, typically `["blendMode", "maskingType", "maskingTarget"]`). |
| `params` | array | Ordered parameter specs (sorted by `order`, 32-bit int). |

## 3. All 14 Parameter Types

| Type | Default JSON Shape | Notes |
|---|---|---|
| `Float` | finite number (e.g. 1.5) | Supports min, max, unit (e.g. "beats", "s", "°", "%"). Required type if parameter is named "angleOffset" on kind:"action". |
| `Int` | 32-bit integer (e.g. 8) | Supports min, max, unit. |
| `Rating` | finite number (e.g. 4) | ADOFAI star/rating slider; supports min, max. |
| `Bool` | boolean (true / false) | Checkbox; in showIf/hideIf compare against "true"/"false" or boolean. |
| `String` | string (e.g. "") | Single-line text. Required type if parameter is named "tag". Optional fileKind marks chart-relative export asset. |
| `LongString` | string (e.g. "") | Multi-line text box. |
| `Color` | 6- or 8-digit hex string (e.g. "ff5454", optional "#") | Native ADOFAI color picker; 8-digit includes alpha. |
| `Choice` | string matching one option key verbatim | Generates a native ADOFAI dropdown enum. Requires 1..64 unique option keys matching /^[A-Za-z_][A-Za-z0-9_]{0,63}$/ (not "value__"). Options may be strings or { value, label: { en, "zh-CN" } }. |
| `Enum:<Name>` | enum member name string or int (e.g. "OutQuad") | Binds to a native ADOFAI CLR enum such as Enum:Ease. |
| `Tile` | [intOffset, "Start" | "ThisTile" | "End"] | Native ADOFAI tile selector; resolve with resolveTargetFloor(inst.floor, ref[1], ref[0]). |
| `Vector2` | [x, y] finite numbers | 2D vector input. |
| `FloatPair` | [a, b] finite numbers | Two-float pair input (e.g. width/height). |
| `File` | chart-relative safe path or "" | Native file picker; automatically collected during chart export. Pair with fileKind (e.g. "Video", "Image", "Audio"). |
| `Note` | none (use "text": { en, "zh-CN" }) | Read-only localized informational banner inside the inspector; stores no runtime value. |

## 4. Parameter Rules, Visibility & Reserved Names

- **Host-bound parameter names**:
  - `tag` MUST have `type: "String"`.
  - `angleOffset` on `kind: "action"` MUST have `type: "Float"` (180° = 1 beat; negative values trigger earlier on timeline!).
- **Reserved names (NEVER declare as params)**:
  - All events: `eventType`, `floor`, `active`, `visible`, `locked`, `selectTarget`, `__pevUid`, and anything starting with `__pev`.
  - Decorations additionally reserve: `decorationImage`, `maskingTarget`.
- **Decoration native passthrough properties** (already exist on native `AddDecoration`; can be referenced in `showIf`/`hideIf` without redeclaring):
  - `position`, `relativeTo`, `pivotOffset`, `rotation`, `lockRotation`, `scale`, `lockScale`, `tile`, `color`, `opacity`, `depth`, `parallax`, `parallaxOffset`, `tag`, `hitbox`, `hitboxEventTag`, `failHitboxType`, `failHitboxScale`, `failHitboxOffset`, `failHitboxRotation`.
- **Visibility conditions (`showIf` / `hideIf`)**:
  - Must be flat arrays of `[paramName, compareValue, ...]` pairs (even length).
  - PEV enforces **strict AND** semantics across all pairs on decorations (fixing ADOFAI's built-in OR quirk).
  - Forward references to parameters declared later in `params` are allowed.

## 5. Archive & Path Security Limits

- Max entries: `4096` | Max expanded & compressed size: `128 MiB` | Max ZIP directory: `2 MiB`
- Per-file limits: `manifest.json` <= `2 MiB`, scripts <= `4 MiB`, icons <= `8 MiB`, assemblies/files <= `64 MiB`, max `runtime/*.dll` count = `64` (unique basenames, case-insensitive).
- All package paths must use canonical `/` separators, no leading `/`, no `..`, no control chars or Windows reserved device names (`CON`, `PRN`, `AUX`, `NUL`, `COM0-9`, `LPT0-9`), no symlinks/reparse points.

---

<a id="section-3-script-api"></a>

# PEV 2.1.0 Light Tier — JavaScript Sandbox API (`pev.*`)

Light-tier scripts (`tier: "script"` or the JS half of `tier: "hybrid"`) run inside a hardened **Jint ES engine** with **zero user trust prompt**. Each phase (compile, playback, editor preview) gets its own **isolated sandbox instance** and unique `ResourceOwnerId`.

## 1. Exact Sandbox Budgets & Fault Isolation

| Limit | Value | Consequence if Exceeded |
|---|---|---|
| Memory | `32 MiB` | Sandbox trips, rolls back all owned visuals/controls, isolated from chart |
| Statements per call | `200,000` | Fault & isolate |
| Cold start / warmup budget | `400 ms` | Fault & isolate |
| `onCompile` / `onStart` budget | `150 ms` | Fault & isolate |
| Per-frame / trigger / rewind budget | `25 ms` | Fault & isolate |
| Regex timeout / recursion depth | `200 ms` / `64` | Fault & isolate |
| JSON payload max size / depth | `1 MiB` / `32` | Call ignored / returns `false` |
| Max overlay boxes / deco quads | `64` / `256` | Extra creations ignored |
| Max compile emits / control keys / shaders | `512` / `128` / `32` | Rejected / ignored |
| Max simultaneous live engines | `32` | Extra engines fault on init |

## 2. Lifecycle Callbacks (Declare as Top-Level JS Functions)

Every `instance` object passed to JS has the exact plain shape:
```js
{
  uid: "hex-string",      // Globally unique EventUid
  id: "pkg.event-id",     // Manifest event ID
  kind: "action",         // "action" | "decoration"
  floor: 12,              // Tile index (int or null)
  enabled: true,          // Whether event is active
  tag: "",                // Native tag string
  params: { /* raw + effective parameter map */ }
}
```

| Callback | Budget | Exact Arguments & Semantics |
|---|---|---|
| `onCompile(instances)` | 150 ms | Runs in an isolated compileOnly sandbox before timeline build. Only pev.native.emitCompile, pev.chart.*, pev.clock(), pev.log() are usable; Writable APIs are no-ops. Any rejected emit rolls back the package compile batch. |
| `onStart(instances)` | 150 ms | Called once when gameplay/playtest begins. Reset transient state here. For kind:"decoration" scripts, inspect instances here because decorations do not receive scheduled action triggers. |
| `onTrigger(instance, ctx)` | 25 ms | Called when play reaches an enabled action instance (in deterministic floor order). ctx = { floor, songPosition, triggerTime, beat, bpm, pitch, isStartReplay }. Never fire one-shot flashes when ctx.isStartReplay is true! |
| `onUpdate(ctx)` | 25 ms | Called every gameplay frame. ctx = { songPosition, dspTime, beat, deltaTime, unscaledDeltaTime, floor, bpm, pitch, paused }. |
| `onLateUpdate(ctx)` | 25 ms | Called after ADOFAI updates camera & transforms. ctx = { songPosition, beat, deltaTime, floor, bpm, pitch, paused }. Ideal for camera.setDelta, overlay.setBox, decoration.projectViewport/setShader. |
| `onPause(paused)` | 25 ms | paused is boolean. Freeze visual progress while paused. |
| `onRewind(ctx)` | 25 ms | Core automatically clears camera delta, overlays, controls, and deco quads first, then invokes onRewind({ floor, isRestart, reason }) where reason is "ExitPlayMode" | "Restart" | "CheckpointRewind". Clear all script arrays/timers here. |
| `onEditorPreview(instances, dt)` | 25 ms | Runs in a separate editor sandbox while editing (outside play mode). Keep lightweight; avoid mutating gameplay controls or triggering flashes. |
| `onDispose()` | 25 ms | Final cleanup before Jint engine disposal. |

## 3. Complete `pev.*` Host API Dictionary

### Logging & Clock
- `pev.log(message)` — Writes to PEV log (max 4096 chars per call, 1 MiB total per sandbox).
- `pev.clock()` → `{ songPosition, visualPosition, dspTime, beat, bpm, pitch, started, paused }`
  - `songPosition` is input-calibrated conductor time (`minusi`, shared with audio & triggers).
  - `visualPosition` is visual-calibrated time (`minusv`).

### Chart Queries (`pev.chart.*`)
- `pev.chart.info()` → `{ tileCount, baseBpm, songOffsetMs }`
- `pev.chart.getTile(floor)` → `{ floor, x, y, bpm, time, midspin, reversed }` or `null`
- `pev.chart.floorToSeconds(floor)` → `number` (tile entry time in seconds)
- `pev.chart.beatsToSeconds(beats, referenceFloor)` → `number` (uses BPM at `referenceFloor`, falling back to `baseBpm`)
- `pev.chart.secondsToBeats(seconds, referenceFloor)` → `number`
- `pev.chart.resolveTargetFloor(sourceFloor, relativeTo, offset)` → clamped `int` (`relativeTo`: `"ThisTile"` | `"Start"` | `"End"`)

### Audio Spectrum (`pev.audio.*`)
- `pev.audio.spectrum(bins)` → `number[]` of FFT magnitudes. `bins` snaps to `64`, `128`, `256`, or `512`.

### Additive Camera Arbitration (`pev.camera.*`, Writable playback/preview only)
- `pev.camera.setDelta(dx, dy, rotationDeg, zoomMul)` — Additive world offset `(dx, dy)`, rotation in degrees, multiplicative zoom (`0.05 < zoomMul < 20`, else `1`). Composes cleanly across packages and native `MoveCamera`.
- `pev.camera.clearDelta()` — Releases this sandbox's camera channel immediately.

### Screen-Space Overlay Boxes (`pev.overlay.*`, max 64 keys, Writable only)
- `pev.overlay.setBox(key, opts)` — Draws a solid colored UI rectangle in normalized viewport coordinates `[0, 1]` (origin bottom-left):
  - `opts = { x: 0.5, y: 0.5, width: 1, height: 1, alpha: 1, color: "#FFFFFF" }`
  - Box is hidden automatically when `alpha <= 0.0005` or `width <= 0` or `height <= 0`.
- `pev.overlay.clearBox(key)` — Destroys and removes box `key`. Always reuse a bounded key pool!

### Decoration Viewport & Custom Shaders (`pev.decoration.*`, max 256 quads)
- `pev.decoration.projectViewport(uid)` → `{ x, y, width, height, centerX, centerY }` in normalized `[0, 1]` viewport coords, or `null` if invisible/offscreen.
- `pev.decoration.setShader(uid, bundlePath, shaderName, uniforms)` — Loads `shaderName` from package-embedded Unity AssetBundle `bundlePath` (max 32 cached shaders per package), attaches a sorting-matched quad onto the decoration, and binds `uniforms` (numbers → `SetFloat`, hex strings → `SetColor`, 2..4 number arrays → `SetVector`).
- `pev.decoration.clearShader(uid)` — Destroys the shader quad & material for `uid`.

### Priority Control Arbitrator (`pev.controls.*`, max 128 keys, Writable only)
- `pev.controls.set(key, value, priority)` → `boolean`. Updates in-place per `(sandbox, key)` so per-frame updates stay O(1). Higher integer `priority` wins (latest wins ties). Auto-rolled back on `onRewind`/`onDispose`.
- `pev.controls.get(key)` → current effective arbitrated value across all packages, or `null`.
- `pev.controls.clear()` — Clears all controls owned by this sandbox.

**All 10 Native Enforced Control Keys:**

| Key | Type | Valid Range | Runtime Effect |
|---|---|---|---|
| `judge.scale` | `double` | [0.05, 20] | Hit judgment timing window multiplier applied once before judgment interception. |
| `camera.zoom` | `float` | [0.05, 20] | Multiplicative camera zoom override arbitrated by highest priority. |
| `hud.visible` | `bool` | bool | Toggles gameplay UI canvas visibility (suppressed while editing in editor). |
| `input.locked` | `bool` | bool | Suppresses new manual player key triggers/releases during simulation ticks; menus and auto remain native. |
| `player.responsive` | `bool` | bool | Overrides scrPlayer.responsive while preserving native LockInput/UnlockInput baselines. |
| `gameplay.noFail` | `bool` | bool | Overrides scrController.noFail for the active override scope. |
| `gameplay.strictHolds` | `bool` | bool | Overrides scrController.strictHolds. |
| `gameplay.infiniteMargin` | `bool` | bool | Overrides scrController.noFailInfiniteMargin. |
| `audio.hitsoundVolume` | `float` | [0, 1] | Overrides scrConductor.hitSoundVolume. |
| `audio.muted` | `bool` | bool | Mutes or unmutes scrConductor.song AudioSource. |

*(Custom package-defined keys are also stored opaquely for inter-event coordination inside a package.)*

### Whitelisted Native ADOFAI Events (`pev.native.*`)
- `pev.native.emitCompile(floor, eventType, props)` → `boolean` (**ONLY inside `onCompile`**, max 512 per script / 8192 per chart; never on a floor with `RepeatEvents`). If any call fails, the entire package's compile batch rolls back!
- `pev.native.trigger(eventType, floor, props)` → `boolean` (Writable playback only; immediate one-shot).

| `eventType` | `emitCompile` | `trigger` (Live) | Accepted Properties | Compile-Only Properties | Constraints |
|---|---|---|---|---|---|
| `Flash` | Yes | Yes | `duration`, `ease`, `plane`, `startColor`, `endColor`, `startOpacity`, `endOpacity` | `angleOffset`, `eventTag` | duration in [0, 4096]; startOpacity/endOpacity in [0, 100]; colors are 6- or 8-hex strings without leading # (or valid hex coerced); plane is Foreground or Background; ease is ADOFAI Ease enum name. Live trigger rejects angleOffset and eventTag. |
| `Bloom` | Yes | Yes | `duration`, `ease`, `enabled`, `threshold`, `intensity`, `color` | `angleOffset`, `eventTag` | duration in [0, 4096]; threshold/intensity in [0, 100]; enabled is Bool; color is 6- or 8-hex string. Live trigger rejects angleOffset and eventTag. |
| `SetConditionalEvents` | Yes | No | `*Tag (any native ADOFAI conditional tag property ending in "Tag", e.g. perfectTag, hitTag, barelyTag, missTag, lossTag, onCheckpointTag)` | — | Compile phase only (onCompile / OnCompileChart). At most one SetConditionalEvents per floor (duplicate floor rejects the package compile batch). Never allowed on a floor that has RepeatEvents. |

---

<a id="section-4-native-contracts"></a>

# PEV 2.1.0 Native & Hybrid Tier — C# `PEV.Contracts` Reference

Native (`tier: "native"`) and Hybrid (`tier: "hybrid"`) packages compile a `.NET Framework 4.8` class library into `runtime/<Name>.dll`. PEV.Core executes native DLLs only after the user approves the package's **SHA-256 assembly fingerprint** once.

## 1. Studio Native Build Environment (`buildNative: true`)

When building via PEV Studio (`pack.py --native` / MCP `build({ buildNative: true })`):
- Requires `ADOFAI_GAME_DIR` set to the ADOFAI installation root + .NET SDK with `net48` targeting pack.
- Compiles all `*.cs` files in the project's `sources` into the path declared in `runtime.assembly` (must be `runtime/<Name>.dll`).
- Automatically references **`PEV.Contracts.dll`** and all **`UnityEngine*.dll`** from `Managed/` (`TargetFramework: net48`, `LangVersion: latest`).
- **Does NOT reference `Assembly-CSharp.dll` or `0Harmony.dll`** by default — use `PEV.Contracts` interfaces (and defensive reflection only if strictly needed for optional editor conveniences like `tileSize`/`editorCollider`).
- For external CLI builds in this repo, packages may optionally import `src/PEV.EventSDK/PEV.EventSDK.props` (source-included helpers: `QuadVisualHelpers`, `CurveBaker`, `CubeLutParser`, `LiveScopeAnalyzer`, `ImGuiColorControls`).

## 2. Entry Point & Optional Module Interfaces

```csharp
public sealed class MyModule : IPevEventModule /*, IExportAssetProvider, IPackageMigrator */
{
    public void Initialize(IPackageContext package, ICoreServices core); // Note: core may be null during offline export!
    public IEventRuntime CreateRuntime(IRuntimeSession session);         // Return null when session.IsCompileOnly if no compile work
    public IEditorPreviewSession CreateEditorPreview(IEditorHost editor);// Return null if no custom editor preview
    public IInspectorWidget CreateInspectorWidget(IEditorHost editor);   // Return null to use pure native ADOFAI inspector
    public void Dispose();
}
```

- **`IRuntimeSession`**:
  - `string ResourceOwnerId` — **CRITICAL**: Unique per-runtime-instance scope token. ALWAYS pass this (never `package.PackageId`) to `CameraPasses`, `CameraArbitrator`, `Audio`, `Overlays`, `Controls`, `Signals`, and `Judgment` so short-lived compile runtimes or fault rollback never wipe a live runtime's resources!
  - `bool IsCompileOnly`, `bool IsEditorPlaytest`, `int StartFloor`, `IReadOnlyList<IParamSnapshot> PackageInstances`.
- **`IEventRuntime : IDisposable`**:
  - `OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances)`
  - `OnSessionStart(IReadOnlyList<IParamSnapshot> instances)`
  - `OnTrigger(IParamSnapshot instance, TriggerContext ctx)`
  - `OnFrameUpdate(FrameContext ctx)` / `OnLateUpdate(FrameContext ctx)`
  - `OnPauseChanged(bool paused)` / `OnRewind(RewindContext ctx)` / `Dispose()`
- **`IExportAssetProvider`** (optional, capability `export.asset-provider`):
  - `IReadOnlyList<ExportAssetRequest> CollectExportAssets(IReadOnlyList<IParamSnapshot> instances)`
  - Runs in an isolated read-only export context (even for disabled instances or sublevels, with `core == null`). Return an empty list for no sidecars; returning `null` or throwing aborts export! Note: `File` params already export automatically.
- **`IPackageMigrator`** (optional, capability `migration.v2`):
  - `bool CanMigrate(string eventId, string fromVersion, string toVersion)`
  - `bool TryMigrate(string eventId, string fromVersion, string toVersion, IDictionary<string, object> parameters, out string error)`

## 3. All 7 Host Surfaces on `ICoreServices` (+ `Editor`)

Check `core.CoreVersion`, `core.ContractVersion`, `core.HostGameVersion`, `core.HasCapability(name)`, and `core.TryGetExtension<T>(out ext)`.

1. **`core.Game` (`IGameBridge`)**:
   - `Chart` (`IChartQuery`): `TileCount`, `BaseBpm`, `SongOffsetMs`, `TryGetTile`, `FloorToSeconds`, `SecondsToBeats`, `BeatsToSeconds`, `ResolveTargetFloor`.
   - `Clock` (`IConductorQuery`): `SongPositionSeconds` (`minusi`), `VisualSongPositionSeconds` (`minusv`), `DspTime`, `Beat`, `CurrentBpm`, `EffectivePitch`, `HasSongStarted`, `IsPaused`.
   - `Planets` (`IPlanetQuery`): `GetPlanets()` → `PlanetSnapshot(Index, WorldPosition, ViewportPosition, Radius, IsAnchor)`.
   - `PlayState` (`IPlayStateQuery`): `IsPlaying`, `IsPaused`, `IsInEditor`, `GetStats()` → `PlayStatsSnapshot` (note: `LiveScore` is `int?` and currently `null` on ADOFAI; never assume non-zero `Score`).
   - `Decorations` (`IDecorationQuery`): `TryGetByUid(uid, out DecorationTransformInfo)`, `FindByTag(tag)` (returns empty on `""`).
   - `Input` (`IInputQuery`): `AnyKeyDown`, `PressedKeyCount`, `IsKeyDown(KeyCode)`, `IsKeyHeld(KeyCode)` (raw Unity frame state, zero gameplay side effects).
   - `Signals` (`IGameSignals`): `Subscribe(ownerId, kind, handler)` / `SubscribeAll(ownerId, handler)` for `Hit`, `Miss`, `Beat`, `TileEnter`, `Checkpoint`, `Fail`, `Clear`, `Pause`, `Resume`, `Rewind`, `KeyPress`.
   - `Judgment` (`IJudgmentInterceptor`): `Register(ownerId, Action<JudgmentRequest> handler, priority)`. Inspect `Floor`, `TimeDiffSeconds`, `IsAngleApproximation`, `FloorBpm`, `ConductorPitch`, `NativeMargin`; mutate `MarginScale` (recomputes native margin) or `OverrideMargin` (e.g. `"Perfect"`, `"TooLate"`). Exceptions roll back all writes from that interceptor.
   - `Mutator` (`IGameMutator`): `TriggerNativeEvent`, `SetDecorationTransform(tag, ...)`, `SetDecorationTransformByUid(uid, ...)` (`opacity` is unit `[0, 1]`), `CreateHudText(text, normalizedPos, fontSize, color)`.
2. **`core.DecorationVisuals` (`IDecorationVisualHost`)**:
   - `MainCamera`, `UiCamera`, `TryGetVisual(uid, out DecorationVisualHandle)`, `TryProjectViewportRect(uid, cam, out Rect)`.
   - `DecorationVisualHandle` exposes `Uid`, `GameObject`, `Transform` (pivot), `NativeRenderer` (`SpriteRenderer` on `childTransform` — **use `NativeRenderer.transform` to inherit native `pivotOffset`!**), `SortingLayerId`, `SortingOrder`, `Depth`, `IsActive`, `IsVisible`, `Tint`, `Opacity`.
3. **`core.CameraPasses` (`ICameraPassHost`)**:
   - `RegisterPass(new CameraPassDescriptor(ownerId, passName, CameraTargetKind.Main|Ui, CameraPassStage.BeforePost|AfterPost|Overlay, order), (src, dst, ctx) => ...)`.
   - *Boundary note*: Stages order PEV passes relative to each other inside PEV's `OnRenderImage`. Always `Graphics.Blit(src, dst)` if skipping work so the target isn't left uninitialized.
4. **`core.CameraArbitrator` (`ICameraArbitrator`)**:
   - `AcquireAdditiveChannel(ownerId, priority)` + `SetAdditiveDelta(channel, CameraTransformDelta)`.
5. **`core.Audio` (`IAudioHost`)**:
   - `SongDspZeroTime`, `CurrentDspTime`, `SongPositionSeconds`, `EffectivePitch`, `IsSongPlaying`, `IsPaused`, `GetSongSpectrum`.
   - `CreateChannel(ownerId, name)` → `IManagedAudioChannel` (`SyncToSongTime`, `FollowSongPitch`, auto pause/rewind/dispose).
   - `RequestSongDuck(ownerId, gainMultiplier, priority)` → `IDisposable` (minimum gain wins, survives rewind until disposed).
6. **`core.Overlays` (`IOverlayHost`)**:
   - `GetOrCreateCanvas(sortingOrder)`, `CreateOverlayRoot(ownerId, name, sortingOrder)`.
7. **`core.Controls` (`IControlArbitrator`)**:
   - `SetOverride(ownerId, ControlKeys.*, value, priority)`, `TryGetEffective(key, out val)`, `ClearOwner(ownerId)`.
8. **`core.Editor` (`IEditorHost`)** (Editor sessions only):
   - `ResourceOwnerId`, `IsInEditor`, `IsPlayingInEditor`, `CurrentFloor`, `AllInstances`, `SelectedInstances`.
   - **Undo/Redo**: ALWAYS wrap parameter or structural writes inside `using (editor.BeginTransaction("Label"))`! For continuous drags, hold ONE transaction for the full drag gesture and commit on mouse up.
   - Structural ops (capability `editor.structural-ops`): `CreateInstance`, `DeleteInstance`, `MoveInstance`, `DuplicateInstances`, `SelectInstances`, `SetTag`, `SetEnabled`, `NotifyPreviewDirty`, `ReportDiagnostic`.

## 4. `IPackageContext` & `IVirtualAssets`

- `package.PackageId`, `Version`, `ChartDirectory`, `CacheDirectory`, `AssemblySha256`, `Log` (`Info/Warn/Error`), `Settings` (`GetBool`), `ResolveChartFile(relativePath)`.
- `package.Assets`: `Exists`, `ReadAllBytes`, `ReadAllText`, `OpenRead`, `LoadAssetBundle`, `LoadTexture(path, TextureLoadOptions)` (assets automatically released on package unload).

## 5. Native Decoration Best Practices (`kind: "decoration"`)

- **`100% × 100% = 1×1 tile`**: Multiply `lossyScale` by `tileSize` (default `1.5f` world units for standard ADOFAI Long tiles) and assign a transparent `(tileSize*100) × (tileSize*100) @ 100 PPU` `Sprite` to `vis.NativeRenderer.sprite` so ADOFAI's native white selection box & gizmos align 1:1 with your rendered effect.
- **`pivotOffset` inheritance**: Read world position/axes from `vis.NativeRenderer != null ? vis.NativeRenderer.transform : vis.Transform`.
- **Unclipped viewport projection**: When projecting a rotated or partially offscreen decoration (like BlackHole or NoiseField), project its 4 world corners or center+half-axes with `cam.WorldToViewportPoint` instead of `TryProjectViewportRect` (which returns an axis-aligned viewport-clamped AABB).
- **Per-depth rendering**: Group custom fullscreen render layers by `(SortingLayerId, SortingOrder, UnityLayer)` and mount child quads under a `UnityEngine.Rendering.SortingGroup` so layers never collide with adjacent depths.

## 6. Non-Event Chart Objects (`objects.v1`, Standalone UMM Mods Only)

Separate UMM mods (not `.event` archives) can store chart-attached non-event data via `ObjectModules.Register("ModId/type", session => ...)` using `IObjectSession` (`Records`, `Revision`, `TryCommit`, `ObjectAsset`).

---

<a id="section-5-studio-workflow"></a>

# PEV Studio (2.1.0) — MCP & Visual Graph Authoring Protocol

`pev-studio` is the companion MCP server and in-game F8 editor mod for authoring, validating, simulating, and packing `.event` archives without touching ADOFAI's live chart file.

## 1. Golden MCP Authoring Loop

1. **Discover**: Call `get_capabilities` (and `get_reference(topic)` for the exact tier/API you need).
2. **Align Intent**: Clarify carrier kind, tier, timing model, and visual behavior with the user before writing code.
3. **Create or Import**:
   - `create_project({ name, packageId, template })` — templates: `pulse`, `shake`, `spectrum`, `blank`, `showcase`.
   - Or `import_package({ name, example })` — clone any of the 7 sealed official `.event` packages as a starting point!
4. **Edit Transactionally (Optimistic Concurrency)**:
   - Every write (`apply_changes`, `undo`, `redo`, `add_asset`, `build`) MUST pass the latest `revision` returned by the previous response (or `open_project`).
   - On `REVISION_CONFLICT`, call `open_project`, inspect what changed (e.g., user edited in F8 Studio), merge carefully, and retry.
   - Use `apply_changes({ name, revision, changes, dryRun: true })` first to inspect JSON Pointer `diff` and `diagnostics` before committing (`dryRun: false`).
5. **Verify & Pack**:
   - Call `validate({ name })` — must have zero `severity: "error"` diagnostics.
   - For graph-backed events, call `simulate_graph` (numeric frame check) and `compile_graph` (inspect generated JS).
   - Call `build({ name, revision, buildNative })` — returns `output` path, `size`, `contentSha256V1`, and (for native/hybrid) `sha256`. Enable `buildNative: true` ONLY for trusted C# sources with `ADOFAI_GAME_DIR` set.
6. **In-Game Test**: User clicks **「重新载入 / 同步 MCP」** inside F8 PEV Studio, installs to a saved test chart, approves native SHA-256 fingerprint if native/hybrid, inserts onto a tile, and plays natively.

## 2. All 13 `apply_changes` Operations

| `op` | Required Fields | Behavior |
|---|---|---|
| `package` | `fields: object` | Shallow-merges top-level `manifest` fields (`version`, `runtime`, `capabilities`, `settings`, `name`, `icon`). |
| `manifest` | `manifest: object` | Replaces the entire `manifest` object atomically. |
| `addEvent` | `id`, `template` (`pulse`\|`shake`\|`spectrum`\|`blank`) | Adds a new script event + initial graph (requires `script` or `hybrid` tier). |
| `removeEvent` | `id` | Removes an event and its graph (cannot remove the last remaining event). |
| `event` | `id`, `fields: object` | Shallow-merges fields onto event `id` (supports renaming `id`; `preferredSlot: null` clears slot). |
| `parameter` | `id`, `name`, `fields: object`, `replace?: bool` | Adds or updates parameter `name` on event `id`. Renaming `fields.name` auto-updates graph `param` nodes and `showIf`/`hideIf` references! |
| `removeParameter` | `id`, `name` | Deletes parameter `name` from event `id`. |
| `graph` | `id`, `graph: { nodes } \| null` | Replaces an event's Visual Graph, or sets `graph: null` to **detach** the graph into editable handwritten JS in `sources`. |
| `node` | `id`, `node: { id, type, x, y, inputs }` | Upserts a Visual Graph node. |
| `removeNode` | `id`, `nodeId` | Deletes a node and strips dangling links from other nodes. |
| `connect` | `id`, `from`, `to`, `input` | Connects output of node `from` to input socket `input` of node `to`. |
| `source` | `path`, `text` | Writes a UTF-8 text source file (e.g. `script/main.js`, `native/MyModule.cs`, `assets/fx.shader`). JS files are syntax-checked on save. |
| `removeFile` | `path` | Removes a file from `sources` or `assets`. |

*Note on binary assets (`add_asset`)*: Binary files (PNG icons, AssetBundles, textures) are immutable once written because undo history may reference them. To replace a binary asset, remove the old path and add under a new path (or keep identical bytes).

## 3. All 17 Visual Graph Nodes (`tier: "script"`)

Graph inputs accept either a literal (`number` or 6/8-hex `color` string) or a wire `{ "node": "<sourceNodeId>" }`. Output socket is `number`, `color`, or `effect`.

| Node Type | Category | Inputs (Defaults) | Output |
|---|---|---|---|
| `param` | 输入 | `name=""` | `number` |
| `constant` | 输入 | `value=1` | `number` |
| `color` | 输入 | `value="C96A40"` | `color` |
| `time` | 时间 | — | `number` |
| `duration` | 时间 | — | `number` |
| `progress` | 时间 | — | `number` |
| `bpm` | 时间 | — | `number` |
| `fft` | 音频 | `bin=0`, `gain=1` | `number` |
| `sum` | 运算 | `a=0`, `b=0` | `number` |
| `multiply` | 运算 | `a=1`, `b=1` | `number` |
| `scale` | 运算 | `value=0`, `scale=1`, `offset=0` | `number` |
| `clamp` | 运算 | `value=0`, `min=0`, `max=1` | `number` |
| `sin` | 运算 | `value=0` | `number` |
| `wave` | 动画 | `time=0`, `cycles=1`, `phase=0` | `number` |
| `envelope` | 动画 | `progress=0`, `attack=0.1`, `release=0.3` | `number` |
| `camera` | 输出 | `x=0`, `y=0`, `rotation=0`, `zoom=1` | `effect` |
| `overlay` | 输出 | `x=0.5`, `y=0.5`, `width=0.2`, `height=0.2`, `alpha=1`, `color="C96A40"` | `effect` |

- **Detaching to custom JS**: Visual Graphs are ideal for quick camera/overlay/spectrum effects. Whenever an event needs `onCompile`, `pev.controls`, `pev.native.trigger`, `pev.decoration`, `onEditorPreview`, or custom branching/state machines, detach the graph (`{ "op": "graph", "id": "<eventId>", "graph": null }`) and write `script/main.js` directly via `op: "source"`!

---

<a id="section-6-cookbook"></a>

# PEV 2.1.0 — Minimal Templates & Top 14 Pitfalls

## 1. Minimal Action Script (`tier: "script"`, Zero Trust Prompt)

```js
// script/main.js — BPM-aware additive camera punch + safe one-shot flash
var active = [], hasCamera = false;

function onStart() { reset(); }
function onRewind() { reset(); }
function onDispose() { reset(); }

function reset() {
  active = [];
  if (hasCamera) pev.camera.clearDelta();
  hasCamera = false;
}

function onTrigger(inst, ctx) {
  if (!inst || !inst.enabled) return;
  var p = inst.params || {};
  var start = ctx.triggerTime != null ? ctx.triggerTime : ctx.songPosition;
  var beats = Math.max(0.05, Number(p.duration) || 1);
  var dur = pev.chart.beatsToSeconds(beats, inst.floor);
  if (!(dur > 0)) dur = beats * 60 / (pev.chart.info().baseBpm || 120);
  if (ctx.songPosition >= start + dur) return;

  // Never replay one-shot native flashes when reconstructing mid-song state!
  if (!ctx.isStartReplay && p.flash) {
    pev.native.trigger("Flash", inst.floor, {
      plane: "Foreground", duration: Math.min(dur, 1), ease: "OutQuad",
      startColor: "ffffff", endColor: "ffffff", startOpacity: 35, endOpacity: 0
    });
  }
  active.push({ start: start, dur: dur, zoom: Number(p.zoom) || 1.15 });
}

function onLateUpdate(ctx) {
  if (ctx.paused) return;
  var zoom = 1, live = 0, any = false;
  for (var i = 0; i < active.length; i++) {
    var a = active[i], t = (ctx.songPosition - a.start) / a.dur;
    if (t >= 1) continue;
    active[live++] = a;
    if (t < 0) continue;
    var ease = 1 - t * t;
    zoom *= 1 + (a.zoom - 1) * ease;
    any = true;
  }
  active.length = live;
  if (any) pev.camera.setDelta(0, 0, 0, Math.max(0.1, Math.min(10, zoom)));
  else if (hasCamera) pev.camera.clearDelta();
  hasCamera = any;
}
```

## 2. Minimal Native Module Pattern (`tier: "native"`)

```csharp
using System;
using System.Collections.Generic;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;
using UnityEngine;

namespace Author.MyEffect
{
    public sealed class Module : IPevEventModule
    {
        private IPackageContext _pkg;
        private ICoreServices _core;

        public void Initialize(IPackageContext package, ICoreServices core) { _pkg = package; _core = core; }
        public IEventRuntime CreateRuntime(IRuntimeSession session) =>
            session == null || session.IsCompileOnly || _core == null ? null : new Runtime(_pkg, _core, session);
        public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) => null;
        public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => null;
        public void Dispose() { _pkg = null; _core = null; }
    }

    internal sealed class Runtime : IEventRuntime
    {
        private readonly IPackageContext _pkg;
        private readonly ICoreServices _core;
        private readonly string _owner;
        private IDisposable _pass;

        public Runtime(IPackageContext pkg, ICoreServices core, IRuntimeSession session)
        {
            _pkg = pkg; _core = core; _owner = session.ResourceOwnerId;
        }

        public void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances) { }
        public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances)
        {
            Reset();
            if (instances.Count == 0 || !_core.HasCapability("camera.pass-stages")) return;
            _pass = _core.CameraPasses.RegisterPass(
                new CameraPassDescriptor(_owner, "MyPass", CameraTargetKind.Main, CameraPassStage.AfterPost),
                (src, dst, ctx) => Graphics.Blit(src, dst));
        }
        public void OnTrigger(IParamSnapshot instance, TriggerContext ctx) { }
        public void OnFrameUpdate(FrameContext ctx) { }
        public void OnLateUpdate(FrameContext ctx) { }
        public void OnPauseChanged(bool paused) { }
        public void OnRewind(RewindContext ctx) => Reset();
        public void Dispose() => Reset();
        private void Reset() { _pass?.Dispose(); _pass = null; }
    }
}
```

## 3. Top 14 Pitfalls to Avoid (Pre-Release Checklist)

1. **Passing `package.PackageId` instead of `session.ResourceOwnerId`**: Temporary compile runtimes dispose right after `ApplyEventsToFloors`; sharing `PackageId` will wipe the main runtime's passes/audio/signals!
2. **Putting `editor.*` or `export.*` in `capabilities.required`**: Causes the entire package to refuse activation in gameplay! Put them in `capabilities.optional` and guard with `core.HasCapability(...)`.
3. **Putting non-storage capabilities in a `script` package's `capabilities.required`**: Script packages may only require `storage.*` or `runtime.stable-floor-order`.
4. **Firing `pev.native.trigger` when `ctx.isStartReplay` is `true`**: Reopening/checkpointing replays past events to rebuild sustained state; never burst old one-shot flashes.
5. **Passing `angleOffset` or `eventTag` to live `pev.native.trigger`**: Rejected! Those properties are compile-only (`emitCompile`).
6. **Emitting `SetConditionalEvents` on a floor that already has one, or emitting anything on a `RepeatEvents` floor**: Rejects and rolls back the entire package's compile batch!
7. **Non-empty `decoration.defaultTag`**: Violates iron rule #2 and fails validation/packing.
8. **Putting custom `groups` on `kind: "decoration"`**: ADOFAI's native `AddDecoration` panel ignores unknown groups; omit `group` on decoration params and rely on `order`.
9. **Using `vis.Transform` instead of `vis.NativeRenderer.transform` on decorations**: `vis.Transform` is the pivot and ignores ADOFAI's native `pivotOffset`; `vis.NativeRenderer.transform` (`childTransform`) includes `pivotOffset`.
10. **Using `TryProjectViewportRect` for rotated or edge-crossing decorations**: It returns a viewport-clamped axis-aligned AABB, inflating rotated radii and clipping offscreen centers. Project the 4 world corners or center+axes with `cam.WorldToViewportPoint` instead.
11. **Opening a new `BeginTransaction` on every `OnGUI` drag frame**: Creates dozens of Undo steps for a single drag! Open ONE transaction on MouseDown and dispose it on MouseUp/release.
12. **Mutating parameters inside `IInspectorWidget` without `TrySet`**: Use `TrySet` + `editor.ReportDiagnostic` so invalid writes never trip and kill the whole widget.
13. **Forgetting `HideFlags.HideAndDontSave` on runtime `Texture2D` / `Mesh` / `Material` / `GameObject`**: Causes resource leaks across scene reloads; always destroy owned Unity objects in `Dispose()`.
14. **Assuming `PlayStatsSnapshot.Score` is populated**: ADOFAI does not expose a native score; `LiveScore` is `null` and `Score` is `0`. Use `Combo`, `Accuracy`, `XAccuracy`, `Progress`, and `MissCount` instead.
