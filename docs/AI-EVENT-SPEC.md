# ADOFAI Custom Events (PEV 3.0.0 LTS) — AI & MCP Authoring Specification

> Generated from `studio/shared/spec.ts` with selected parity checks against released `PEV.Core 3.0.0` LTS & `PEV.Contracts` ABI v2 (Contract 1, released 2027-01-02).
> Feed this document to any AI coding assistant, or connect your AI client to the `pev-studio` MCP server (`Mods/PEV.Studio/studio/server/mcp.mjs`) to create, statically validate, preview graphs, and pack `.event` packages end-to-end. The MCP server never executes package JavaScript.

## Table of Contents
1. [PEV 3.0.0 LTS Architecture, Iron Rules & Intent Decision Matrix](#section-1-overview)
2. [PEV Schema 2 manifest.json Specification](#section-2-manifest)
3. [PEV 3.0.0 JavaScript Sandbox API (pev.*)](#section-3-script-api)
4. [PEV 3.0.0 Native C# PEV.Contracts Reference](#section-4-native-contracts)
5. [PEV Studio 3.0.0 MCP & Visual Graph Workflow](#section-5-studio-workflow)
6. [PEV 3.0.0 Copy-Ready Templates & Top 14 Pitfalls](#section-6-cookbook)

---
<a id="section-1-overview"></a>

# PEV 3.0.0 LTS + PEV Studio — Architecture & Intent Alignment Guide

PEV.Core `3.0.0` (Contract ABI v2, Manifest Schema 2) is the released **v3.0.0 LTS feature-agnostic micro-core** for *A Dance of Fire and Ice* (ADOFAI), released 2027-01-02. See docs/TRANSLATOR-CONTRACT.md and docs/SUPPORTED.md. All custom event logic, parameters, icons, shaders, and UI live strictly inside self-contained `.event` ZIP packages.

## 1. The 6 Iron Rules (Non-Negotiable for Every `.event`)

1. **Choose the lightest tier that satisfies the user's intent**:
   - Prefer `tier: "script"` (Jint JS sandbox) whenever possible — it runs **immediately with zero trust prompt** for any player opening a chart.
   - Use `tier: "native"` or `tier: "hybrid"` (C# `.NET Framework 4.8` DLL) only when the effect truly requires `ICameraPassHost`, ComputeShaders, custom meshes/RenderTextures, `IGameSignals`, `IJudgmentInterceptor`, `IAudioHost` channels/ducking, `IPlanetQuery`, `IInspectorWidget`, `IExportAssetProvider`, or `IPackageMigrator`.
2. **Respect native ADOFAI carriers**:
   - `kind: "action"` lives on a tile (persisted via lossless `EditorComment` carrier whose comment begins with the contract prefix `@PEV2 ` followed by JSON).
   - `kind: "decoration"` is a native object row (`AddDecoration` by default; optional `decoration.nativeType` can select `AddParticle`, `AddText`, or `AddObject`). All payload is in a trailing space-separated `pev3:<base64url>` token in the native `tag`; `decorationImage` and `maskingTarget` are no longer forcibly hidden by the PEV host (empty unless the player or the event uses an image); three official manifests deliberately use `hideNative` for native semantics their custom renderers do not implement (NoiseField blendMode; BlackHole blendMode/maskingType/maskingTarget; Video maskingType/maskingTarget/syncFloorDepth). These are explicit v3.0.0 LTS specification boundaries — do not claim all native fields are returned, and disclose any hidden fields. PEV strips the token from the inspector, decoration list, native tags, `gameObject.name`, and `IParamSnapshot.Tag`; the event receives only the user's tag.
   - **The user tag is free-form except for the reserved carrier suffix**: multiple words are allowed, but a trailing space-separated token starting with `pev3:` is reserved for PEV storage. Do not end player tags with `pev3:...`; such tokens are treated as carriers (and malformed ones become read-only placeholders). `decoration.defaultTag` MUST be `""` (or omitted) because the runtime appends its own token after it. Legacy `pev2:` + `pev/<id>` charts are read-only compatible and migrate to `pev3:` on save.
3. **Prefer native inspector controls over custom UI**:
   - Use native `Choice`, `Float`, `Int`, `Bool`, `Color`, `Tile`, `Vector2`, `FloatPair`, `Enum:Ease`, `File`, `Note` parameters so the inspector looks 100% native to ADOFAI.
   - For `kind: "decoration"`, follow the **`scale = [100, 100]` = 1×1 ADOFAI tile (`tileSize × tileSize`, 1.5×1.5 world units on standard Long tiles)** convention and sync a transparent carrier sprite if you draw custom geometry.
4. **Strict single-package self-containment**:
   - A `.event` package reads only from its own ZIP archive (`IVirtualAssets`) or explicitly declared chart-relative files (`File` param / `IExportAssetProvider`). Never depend on another `.event` package.
5. **Time-reversibility & clean resource ownership**:
   - Every visual, audio, camera, control, signal, and judgment effect MUST cleanly reset in `onRewind`/`OnRewind` and `onDispose`/`Dispose`.
   - Never fire one-shot bursts (like `pev.native.trigger("Flash", ...)`) when `ctx.isStartReplay` is `true`.
   - Native modules MUST pass `session.ResourceOwnerId` (or `editor.ResourceOwnerId`) — never raw `package.PackageId` — when registering passes, audio, signals, judgments, overlays, or controls.
6. **Never assume core changes**:
   - Never assume changes to `PEV.Core` or `PEV.Contracts`. Always gate optional host features with `core.HasCapability(...)` and put editor-only capabilities (`editor.*`, `export.*`) in `capabilities.optional`, NOT `capabilities.required`.

## 2. Intent-to-Architecture Decision Matrix

| User Intent | Tier | Kind | Primary APIs | Reference |
|---|---|---|---|---|
| Camera shake, zoom punch, sway, beat-synced camera motion | `script` | `action` | pev.camera.setDelta / clearDelta, pev.chart.beatsToSeconds, pev.chart.resolveTargetFloor | ScreenShake.event / CameraWarp.event / template: "shake" |
| Simple HUD bars, flash bands, vignette rectangles, audio-reactive spectrum bars | `script` | `action` | pev.overlay.setBox / clearBox (<=64 boxes), pev.audio.spectrum(64..512), pev.native.trigger("Flash") | Pulse.event / template: "pulse" or "spectrum" |
| Gameplay rule tweaks (zoom override, judge window scale, no-fail, input lock, HUD hide, hitsound/music mute) | `script` | `action` | pev.controls.set(key, value, priority) / get / clear | template: "showcase" (script/main.js) |
| Compile-time native Flash / Bloom / SetConditionalEvents orchestration | `script` | `action` | onCompile + pev.native.emitCompile(floor, "Flash" \| "Bloom" \| "SetConditionalEvents", props) | template: "showcase" (script/main.js) |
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

## 4. All 14 Core Capabilities (v3.0.0 LTS baseline) (`PEV.Core 3.0.0`)

| Capability ID | Script `required`? | Editor Only? | Meaning |
|---|---|---|---|
| `storage.v2` | Yes | No | Schema 2 manifests, pev3: tag carriers on AddDecoration/AddParticle/AddText/AddObject, and pev.packages chart dependency locking. |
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

## 6. v3.0.0 LTS Security, Trust & Resource Boundaries

- **Studio/MCP never execute package JavaScript.** There is no `simulate_script` tool, no Node `vm` script-simulation tool, and no opt-in switch or environment variable (the historical `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION` enables nothing). `validate` is static analysis and `simulate_graph` is a numeric graph preview; runtime script behavior and real Jint timing require an in-game playtest.
- **Trust is narrow.** TrustGate is first-use SHA-256 TOFU over the `runtime/**/*.dll` byte set only; it does not cover scripts, assets, manifest entry declarations, authors or the whole package. The same DLL-set digest shares one approval. Revocation takes full effect on the next load/restart; already-loaded assemblies cannot be unloaded while the game runs, so revocation is not an immediate kill switch. Once trusted, native code runs in-process with the user's privileges.
- **Resource caps (official modules and script sandbox):** scripts — 256 MiB aggregate memory (32 MiB/engine, at most 8 concurrently admitted engines) and 2000 ms aggregate CPU per rolling 5000 ms window; ColorGrading — 16 MiB per LUT file, cache 8 entries/12 MiB estimated, 8 active layers per module; Video — FFmpeg global concurrency 2, queue 16, 60 s wait, cache 64 entries/256 MiB, RT ≤ 8,294,400 pixels per surface, global 8 RTs/128 MiB estimated, 16 surfaces per session, only `ffmpeg` resolved from trusted absolute entries of the system PATH; NoiseField — 12 layers globally and 256 MiB estimated render-texture budget. These are bounded best-effort budgets, not an OS sandbox for trusted third-party native code.
- **Known native-field boundary.** The host no longer force-hides `decorationImage`/`maskingTarget` on ordinary carriers, but BlackHole (`blendMode/maskingType/maskingTarget`), Video (`maskingType/maskingTarget/syncFloorDepth`) and NoiseField (`blendMode`) use `hideNative` for native semantics their custom renderers do not implement. Do not claim every native field is returned.
- **Compatibility scope.** LTS covers Contract 1 events plus old 2.0/2.1 packages and charts. `v3.0.0-rc.1` is a historical pre-release and is not supported; old rc.1 charts containing official event rows must remove and re-add those events or migrate them. Core/Host internals are not frozen; future ADOFAI/Unity adaptation is handled in Host/Core without changing the developer language. No fixed calendar SLA/EOL is promised.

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
  "legacyContentSha256V1": ["<optional 64-hex old contentSha256V1>"],
  "legacyAssemblySha256V1": ["<optional 64-hex old runtime DLL-set sha256>"],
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
- **`legacyContentSha256V1` / `legacyAssemblySha256V1`**: optional package-level arrays of unique 64-hex fingerprints used only so old chart/package locks can still select this provider during migration. `legacyContentSha256V1` lists previous package content hashes; `legacyAssemblySha256V1` lists pre-content-hash native DLL-set hashes from v2.0.0 locks. They do not relax trust approval for new native binaries and do not change the event data version. Never invent old hashes; only list fingerprints of your own previously published packages.
- **`capabilities`**:
  - `required` and `optional` arrays of unique capability IDs (case-insensitive, <= 128 total, each 1..128 chars).
  - **CRITICAL**: For `tier: "script"`, `capabilities.required` may ONLY contain `storage.*` or `runtime.stable-floor-order`.
  - **CRITICAL**: Never put `editor.*` or `export.*` in `capabilities.required` if the package must activate during gameplay! Put them in `capabilities.optional` and check `core.HasCapability(...)` at runtime.
- **`settings`**: Global per-package toggles rendered in UMM settings panel. **Only `type: "Bool"` is editable/supported** (read in native C# via `package.Settings.GetBool(name, fallback)`; scripts cannot read package settings).

## 2. Event Entry Fields

| Field | Type | Rules & Defaults |
|---|---|---|
| `id` | string | Required. Globally unique, not `"pev.missing"`, no whitespace, control chars, `/`, `\`, `:`. |
| `kind` | `"action"` \| `"decoration"` | Default `"action"`. |
| `category` | string | One of: `Gameplay`, `TrackFx`, `DecorationFx`, `VisualFx`, `FxModifiers`, `Conveniences`, `Jank`. (`"Favorites"` is rejected and falls back to `VisualFx`.) |
| `name` | string \| locale map | Localized button/title text. Keys normalized: `en`/`English`, `zh-CN`/`zh`/`ChineseSimplified`, `zh-TW`/`ChineseTraditional`, `ja`/`Japanese`, `ko`/`Korean`. |
| `icon` | string | Optional package-relative PNG/image path (<= 8 MiB). Inherits package `icon` if omitted. |
| `preferredSlot` | int >= 1 | Optional 1-based slot hint within category (vanilla buttons take priority; collisions shift cleanly). |
| `allowFirstFloor` | bool | Default `true`. Set `false` to disallow placement on floor 0. |
| `script` | string | Optional per-event JS entry override for `script`/`hybrid` tiers (package `runtime.script` must still exist as default). |
| `groups` | array | Optional inspector tabs for `kind:"action"`: `[{ "name": "Basic", "icon": "Misc", "default": true, "label": { "en": "Basic", "zh-CN": "基础" } }]`. **Note**: Do NOT put custom `groups` on `kind:"decoration"` (ADOFAI AddDecoration uses its own native groups; unknown group names fall back to default group). |
| `decoration` | object | For `kind:"decoration"` only: `nativeType` (optional; `AddDecoration` default, or `AddParticle`/`AddText`/`AddObject`), `defaultColor` (6/8 hex), `defaultTag` (**MUST be `""` or omitted**), `listName` (locale map), `hideNative` (string array of native fields to hide; only hide what is genuinely not implemented). |
| `params` | array | Ordered parameter specs (sorted by `order`, 32-bit int). |

## 3. All 14 Parameter Types

| Type | Default JSON Shape | Notes |
|---|---|---|
| `Float` | finite number (e.g. 1.5) | Supports min, max, unit (e.g. "beats", "s", "°", "%"). Required type if parameter is named "angleOffset" on kind:"action". |
| `Int` | 32-bit integer (e.g. 8) | Supports min, max, unit. |
| `Rating` | finite number convertible to Int32 (e.g. 4) | ADOFAI star/rating slider; default must fit Single and host Convert.ToInt32; min/max must be exact Int32. |
| `Bool` | boolean (true / false) | Checkbox; showIf/hideIf comparison must be exactly "true", "false" or "Enabled" (JSON booleans normalize to "true"/"false"). |
| `String` | string (e.g. "") | Single-line text. Required type if parameter is named "tag". Optional fileKind marks chart-relative export asset. |
| `LongString` | string (e.g. "") | Multi-line text box. Runtime translates this to ADOFAI's real "Text" PropertyInfo key; legacy manifests may still spell it "Text". |
| `Color` | 6- or 8-digit hex string (e.g. "ff5454", optional "#") | Native ADOFAI color picker; 8-digit includes alpha. |
| `Choice` | string matching one option key verbatim | Generates a native ADOFAI dropdown enum. Requires 1..64 unique option keys matching /^[A-Za-z_][A-Za-z0-9_]{0,63}$/ (not "value__") and a default matching one key exactly; min/max are rejected. Options may be strings or { value, label: { en, "zh-CN" } }; a present non-null object value must be a string (Core/pack ignore null/missing/empty entries; Studio reports them as errors). Generated dropdown types are cached by options (INCLUDING ORDER)+labels for the whole editor process with a hard budget of 4096 distinct types; before publish each chart reserves the remaining budget per package and isolates a package that does not fit without consuming slots, so earlier packages can exhaust the budget until editor restart. |
| `Enum:<Name>` | exact enum member name or defined integer (e.g. "OutQuad") | Binds to a loaded native CLR enum such as Enum:Ease (aliases Ease/ParticleArcMode, full names or assembly-qualified names). Unknown types/non-enums/undefined members are rejected; numeric strings and combinations are rejected. Default may be omitted only when 0 is a defined member. Core accepts an unparseable assembly-qualified legacy type only when options/default form a valid fallback Choice. Studio/pack can validate Enum types only against an explicitly configured local host enum catalog generated from the local game installation with tools/HostEnumCatalog (source bundled inside PEV.Studio/tools/HostEnumCatalog/ with zero game data, or in the repository root; pass the output via PEV_HOST_ENUMS_PATH, or pack_event --host-enums); no catalog is bundled, committed or auto-discovered. Without one, Enum: parameters fail closed as unverifiable while non-Enum types still validate. With a local r152 raw-metadata catalog of all 182 Managed DLLs (a superset of assemblies actually loaded at runtime), unqualified simple names other than Ease/ParticleArcMode/DecPlacementType/LevelEventType/TileRelativeTo/DayOfWeek must be qualified, and a full name present in more than one assembly also requires an assembly qualifier. Custom/not-yet-loaded assemblies are not runtime-equivalent. |
| `Tile` | [intOffset, "Start" \| "ThisTile" \| "End"] | Native ADOFAI tile selector; direction is case-sensitive, min/max must be exact Int32, and resolve with resolveTargetFloor(inst.floor, ref[1], ref[0]). |
| `Vector2` | [x, y] finite numbers | 2D vector input. |
| `FloatPair` | [a, b] finite numbers | Two-float pair input (e.g. width/height). Default is REQUIRED (host Validate dereferences it on NaN); min/max must be finite Single-range numbers. |
| `File` | chart-relative safe path or "" | Native file picker; automatically collected during chart export. fileKind (e.g. "Video", "Image", "Audio") is optional; omitted defaults to "Audio". |
| `Note` | none (use "text": { en, "zh-CN" }) | Read-only localized informational banner inside the inspector; stores no runtime value. |

Only the types in this table plus `Enum:<Name>` are manifest parameter types. The runtime rejects other names (including internal ADOFAI `PropertyType` names such as `MinMaxGradient`, `Vector2Range` or `Export`) when parsing the manifest. `LongString` is translated to ADOFAI's real `"Text"` PropertyInfo dictionary key automatically; the legacy alias `"Text"` is still accepted in old manifests. `File` always supplies a host `fileType` (default `"Audio"` when `fileKind` is omitted).

**Static `Enum:` validation and the local host enum catalog:** no host enum catalog is committed to this repository or shipped in Studio ZIPs, bundles or event packages. Studio `validate`, the MCP server and `tools/pack_event.py` verify `Enum:<Name>` types/members/defaults only against an explicitly configured local catalog generated with `tools/HostEnumCatalog` (source bundled with zero game data inside `PEV.Studio/tools/HostEnumCatalog/` so Studio users do not need to clone the repository) from the user's own legal ADOFAI r152 installation. Write it outside the repository (e.g. `$env:LOCALAPPDATA/PEV/host-enums-r152.json`) and pass it via `PEV_HOST_ENUMS_PATH` (Studio/MCP process environment) or `--host-enums` (`pack_event.py`; `node build.mjs --host-enums` for a Studio build self-check). Without a catalog, `Enum:` parameters fail closed as unverifiable while non-Enum parameters still validate. Reference r152 counts: 182 Managed DLLs scanned, 110 assemblies with enums, 3419 enums, 32953 members. Static metadata is a superset of the assemblies loaded at runtime and is not runtime-reflection equivalent; see KNOWN-ISSUES. Historical public copies of the formerly committed host enum catalog are a disclosed redistribution risk, not a current deliverable. Public CI uses a synthetic, non-game-derived fixture.

## 4. Parameter Rules, Visibility & Reserved Names

- **Host-bound parameter names**:
  - `tag` MUST have `type: "String"`.
  - `angleOffset` on `kind: "action"` MUST have `type: "Float"` (180° = 1 beat; negative values trigger earlier on timeline!).
- **Reserved names (NEVER declare as params)**:
  - All events: `eventType`, `floor`, `active`, `visible`, `locked`, `selectTarget`, `__pevUid`, and anything starting with `__pev`.
  - Decorations additionally reserve: `decorationImage`, `maskingTarget`.
- **Native visibility boundary (disclosed):** the PEV host no longer force-hides `decorationImage`/`maskingTarget` on ordinary carriers. Official BlackHole (`blendMode/maskingType/maskingTarget`), Video (`maskingType/maskingTarget/syncFloorDepth`) and NoiseField (`blendMode`) use `hideNative` because their custom renderers do not implement those native semantics. Never claim all native fields are returned; disclose any `hideNative` fields in your own event.
- **Decoration native passthrough properties** (already exist on native `AddDecoration`; can be referenced in `showIf`/`hideIf` without redeclaring):
  - `position`, `relativeTo`, `pivotOffset`, `rotation`, `lockRotation`, `scale`, `lockScale`, `tile`, `color`, `opacity`, `depth`, `parallax`, `parallaxOffset`, `tag`, `hitbox`, `hitboxEventTag`, `failHitboxType`, `failHitboxScale`, `failHitboxOffset`, `failHitboxRotation`.
- **Native passthrough type safety**: a declared parameter reuses the bare native field only when its manifest type is strictly compatible with that family's real `PropertyInfo.type` (and, for `Enum:<Name>`, with the host `enumType`). `String`/`LongString` may feed native `Color` for legacy hex colors; a string never feeds `AddParticle.color` (`MinMaxGradient`). `Choice` never reuses a native enum. An incompatible declaration is published under a generated `__pev_...` key instead and does not drive or overwrite the native field. Do not declare `MinMaxGradient`.
- **Visibility conditions (`showIf` / `hideIf`)**:
  - Must be flat arrays of `[paramName, compareValue, ...]` pairs (even length).
  - Each reference must name a declared parameter in the same event; decoration manifests may also reference undeclared native passthrough fields listed above. Unknown references are rejected.
  - Undeclared native references must exist on the selected `decoration.nativeType` family: AddDecoration owns all listed native fields; AddText omits tile/hitbox/failHitbox*; AddParticle omits opacity/tile/hitbox/failHitbox*; AddObject omits color/opacity/tile/hitbox/failHitbox*. A reference to a field missing from that family would make host `propertiesInfo[key]` throw.
  - Comparison values must be scalar strings/booleans/finite numbers. For `Int`/`Rating` targets the text must parse as an Int32 integer; for `Float` it must be a finite number string; for `Bool` it must be exactly `"true"`, `"false"` or `"Enabled"` after boolean normalization. Other targets compare text without numeric conversion.
  - PEV enforces **strict AND** semantics across all pairs on decorations (fixing ADOFAI's built-in OR quirk).
  - Forward references to parameters declared later in `params` are allowed.
- **Numeric defaults and bounds**:
  - All defaults are validated before host construction: `Float` single-range finite number; `Int` exact Int32 JSON integer; `Rating` finite number that host `Convert.ToInt32` can round into Int32; `Bool` boolean; string types strings; `Vector2`/`FloatPair` two finite single-range numbers (FloatPair default required); `Tile` exact Int32 plus case-sensitive direction; `Note` unrestricted.
  - `min`/`max` are accepted only for `Int`/`Rating`/`Tile` (exact Int32) and `Float`/`FloatPair` (finite Single range), with `min <= max`. Bounds on any other type (including `Choice`, `Bool`, `String`, `Vector2`, enums) are rejected.
  - `order` must be an Int32 integer (or omitted/null); `hidden` must be a boolean.

## 5. Archive & Path Security Limits

- Max entries: `4096` | Max expanded & compressed size: `128 MiB` | Max ZIP directory: `2 MiB`
- Per-file limits: `manifest.json` <= `2 MiB`, scripts <= `4 MiB`, icons <= `8 MiB`, assemblies/files <= `64 MiB`, max `runtime/*.dll` count = `64` (unique basenames, case-insensitive).
- All package paths must use canonical `/` separators, no leading `/`, no `..`, no control chars or Windows reserved device names (`CON`, `PRN`, `AUX`, `NUL`, `COM0-9`, `LPT0-9`), no symlinks/reparse points.
- `tools/pack_event.py` preserves arbitrary package resource layouts (`shaders/`, `locales/`, `data/`, `Assets/`, extensionless `LICENSE`/`NOTICE`, files such as `dialog.log.json`, etc.). It rejects symlinks/reparse points and hard links (`st_nlink > 1` on collected files; excluded names are skipped first), and excludes development artifacts (`.cs`, `.csproj`, `.pdb`, `.user`), case-insensitive VCS/editor/build output directories (`bin`/`obj`/`.vs`/`__pycache__`), hidden/system-attributed entries, dot-files/directories, and known secret/log/editor/package-cache names/suffixes: `.log`, `.log.<digits>[.gz]`, `.log.old/gz/bz2/xz/zip/txt`, `.log.YYYY-MM-DD[.gz]`, `.key`, `.pem` (including `.pem.*`), `.key.*`, `.pfx`, `.p12`, `.env`/`.env.*`, `.tmp`, `.bak`, `.swp`, `.swo`, `.ppk`, `.kdbx`, `.jks`, `.gpg`, `.ovpn`, `.ulf`, `.adofai`, `.adozip`, `.event`, `.zip`; and non-image names/prefixes `id_rsa`/`id_dsa`/`id_ecdsa`/`id_ed25519` (including `_sk` variants), `private_key`/`private-key`, `client_secret`, `service_account`/`service-account`, `credentials`, `token_`/`token.`, `unity_lic*`, plus exact names `secrets.json`, `credentials.json`, `token.json`, `server.p8`, `server.keystore`, `backup.kdb`, `private-key.txt`, `id_rsa.txt`. This is credential hygiene, not content DLP: authors remain responsible for not placing secrets in normal asset files or distributing hardlinked/copied data.

---

<a id="section-3-script-api"></a>

# PEV 3.0.0 Light Tier — JavaScript Sandbox API (`pev.*`)

Light-tier scripts (`tier: "script"` or the JS half of `tier: "hybrid"`) run in the **Jint ES engine**. Script-only packages need no approval. Hybrid packages require Core approval of the native fingerprint before activation. Each phase (compile, playback, editor preview) gets its own **isolated sandbox instance** and unique `ResourceOwnerId`.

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
| Process-wide aggregate script memory | `256 MiB` (32 MiB per engine; at most **8** concurrently admitted engines) | Admission fails; the excess engine faults on init while existing engines keep running |
| Process-wide aggregate script CPU | `2000 ms` per rolling `5000 ms` window across all live engines | When the window total exceeds the budget, a caller whose own samples exceed its fair share (`2000 ms / live engines`) is isolated; light peers keep running |
| Max simultaneous live engines | Quota `32`, but at most **8** can be admitted concurrently by the 256 MiB aggregate memory budget | Additional engines fault on init |

The first successful callback gets at least `400 ms`. Later calls use the normal budgets above. **On Windows these time budgets are measured as current-thread CPU time (kernel+user), so OS scheduler preemption under heavy load does not count against a legitimate script; CPU-heavy loops that stay under the statement limit are isolated by the CPU budget, while tight empty loops are normally isolated first by the 200,000 statements-per-call limit. The CPU-time reading has OS tick granularity and is also checked when a call returns for single long statements; `Atomics`/`SharedArrayBuffer` are unavailable in the sandbox. Non-Windows hosts fall back to monotonic wall-clock time.** First use of Jint/Unity interop can exceed the frame budget even for short scripts. Studio overlay graphs initialize and immediately clear a zero-size transparent box in `onStart`. Check the Core log during a cold game launch. A clean validation report or numeric simulation cannot demonstrate runtime timing.

Process-wide accounting: every script engine reserves its 32 MiB against the 256 MiB aggregate memory budget, so at most 8 engines run concurrently even though the raw engine quota is 32; a 9th engine fails admission on init. CPU samples are summed across all live engines in a rolling 5000 ms window; when the aggregate 2000 ms budget is exceeded, a caller whose own sample total exceeds its fair share is isolated while light peers keep running. Disposing or tripping an engine drops its reservation and samples so remaining packages recover.

Studio/MCP never executes package JavaScript. There is no `simulate_script` tool, no Node `vm` script-simulation tool, and no opt-in switch or environment variable; `validate` is static and `simulate_graph` is a numeric graph preview only. Runtime script behavior and real Jint timing must be verified by an in-game playtest.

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
| `onRewind(ctx)` | 25 ms | Core automatically clears camera delta, overlays, controls, and deco quads first, then invokes onRewind({ floor, isRestart, reason }) where reason is "ExitPlayMode" \| "Restart" \| "CheckpointRewind". Clear all script arrays/timers here. |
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

# PEV 3.0.0 Native & Hybrid Tier — C# `PEV.Contracts` Reference

Native (`tier: "native"`) and Hybrid (`tier: "hybrid"`) packages compile a `.NET Framework 4.8` class library into `runtime/<Name>.dll`. PEV.Core executes native DLLs only after the user approves the package's **SHA-256 assembly fingerprint** once.

## 1. Studio Native Build Environment (`buildNative: true`)

When building via PEV Studio or MCP with `build({ name, revision, buildNative: true })`:
- Compile only reviewed sources. The temporary project isolates build inputs, but dotnet runs with the current user’s privileges. Importing a package grants no consent to compile or load it.
- Requires `ADOFAI_GAME_DIR` set to the ADOFAI installation root + .NET SDK with `net48` targeting pack.
- Compiles all `*.cs` files in the project's `sources` into the path declared in `runtime.assembly` (must be `runtime/<Name>.dll`).
- Automatically references **`PEV.Contracts.dll`** from the installed Core and all **`UnityEngine*.dll`** from `Managed/` (`TargetFramework: net48`, `LangVersion: latest`). When **`PEV.Host.ADOFAI.dll`** is present in the installed Core (or built in this repo), Studio also copies it to the isolated refs directory so package C# can reference concrete Host services; Contracts-only packages remain unaffected. Studio does NOT import this repository's `PEV.EventSDK.props`/helper sources automatically, so official NoiseField (which uses `PEV.EventSDK.Visual` helpers and extra Unity module references) still needs those dependencies supplied before it can be built solely through Studio.
- **Does NOT reference `Assembly-CSharp.dll` or `0Harmony.dll`** by default — use `PEV.Contracts` interfaces (and defensive reflection only if strictly needed for optional editor conveniences like `tileSize`/`editorCollider`).
- For external CLI builds in this repo, packages may optionally import `src/PEV.EventSDK/PEV.EventSDK.props` (source-included helpers: `QuadVisualHelpers`, `CurveBaker`, `CubeLutParser`, `LiveScopeAnalyzer`, `ImGuiColorControls`).

## 2. Entry Point & Optional Module Interfaces

```csharp
// Signature outline only. See cookbook for a compilable implementation.
public sealed class MyModule : IPevEventModule /*, IExportAssetProvider, IPackageMigrator */
{
    public void Initialize(IPackageContext package, ICoreServices core); // core is always non-null; during offline export it is a restricted ExportScope (see below)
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
  - Runs in an isolated read-only export context (even for disabled instances or sublevels). The module's `Initialize(IPackageContext package, ICoreServices core)` receives a **non-null** pair: the read-only `ExportScope` and its `ScopedServices` wrapper. In that context `core.HasCapability("scope.export-only")` is `true` and `core.Capabilities` contains only `storage.v2`, `export.asset-provider` and `scope.export-only`. `core.Game` is still a non-null scoped wrapper whose underlying game services are unavailable, so do not test `core.Game == null` or dereference game surfaces to detect export; check the capability and skip bundle/shader/GPU loads and runtime registration in `Initialize`. `CollectExportAssets(instances)` receives only the parameter snapshots. Normal runtime scopes do **not** advertise `scope.export-only`, and manifests must not list it in `capabilities.required` or `capabilities.optional` (the runtime and Studio validator reject it). Return an empty list for no sidecars; returning `null` or throwing aborts export! Note: `File` params already export automatically.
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

## 7. v3.0.0 LTS Trust, Revocation, Native-Field & Resource Boundaries

- **TrustGate scope:** native DLLs execute in-process with the user's privileges only after the user approves the package's DLL-set SHA-256 fingerprint. Trust is first-use TOFU over the `runtime/**/*.dll` byte set only; it does not cover scripts, assets, manifest entry declarations, authors or the package as a whole. The same DLL-set digest shares one approval. There is no publisher signature, SBOM or provenance attestation.
- **Revocation:** revoking removes the persisted trust record, but it takes full effect only on the next load/restart. Assemblies already loaded at runtime cannot be unloaded, so revocation is not an immediate kill switch and does not stop an active module mid-session.
- **Native field boundary:** the host no longer force-hides `decorationImage`/`maskingTarget` on ordinary carriers. Official BlackHole (`blendMode/maskingType/maskingTarget`), Video (`maskingType/maskingTarget/syncFloorDepth`) and NoiseField (`blendMode`) use `hideNative` because their custom renderers do not implement those native semantics. Do not claim all native fields are returned.
- **Official module resource limits (v3.0.0 LTS):**
  - **ColorGrading:** LUT single file ≤ 16 MiB; LUT cache 8 entries / 12 MiB estimated; 8 active layers per module.
  - **Video:** FFmpeg global concurrency 2, queue 16, queue wait 60 s; cache 64 entries / 256 MiB; RT per surface ≤ 8,294,400 pixels (larger sources downscaled); global 8 RTs / 128 MiB estimated; 16 surfaces per session; only `ffmpeg` resolved from trusted absolute entries of the system PATH.
  - **NoiseField:** 12 depth layers globally; 256 MiB estimated render-texture budget process-wide.
- **Script sandbox (for hybrid modules' JS half):** 32 MiB per engine, 256 MiB aggregate memory with at most 8 concurrently admitted engines, 2000 ms aggregate CPU per rolling 5000 ms window, `Atomics`/`SharedArrayBuffer` unavailable. Studio/MCP never executes package JavaScript; there is no `simulate_script` tool or opt-in switch.
- These caps are bounded best-effort budgets for the official modules and the script sandbox; they do not sandbox trusted third-party native code.

## ABI declarations by file (reference only)

```csharp
using System;
using UnityEngine;

namespace PEV.Contracts.Arbitration
{
    /// <summary>Composable additive/multiplicative camera contribution applied without pinning the native camera.</summary>
    public struct CameraTransformDelta
    {
        public Vector2 PositionOffset;
        public float RotationOffsetDegrees;
        public float ZoomMultiplier;

        public static CameraTransformDelta Identity => new CameraTransformDelta
        {
            PositionOffset = Vector2.zero,
            RotationOffsetDegrees = 0f,
            ZoomMultiplier = 1f
        };
    }

    /// <summary>Arbitrates concurrent camera contributions across multiple .event packages.</summary>
    public interface ICameraArbitrator
    {
        /// <summary>Sets or updates an additive camera delta owned by one handle. Automatically cleared on Dispose/Rewind.</summary>
        IDisposable AcquireAdditiveChannel(string ownerId, int priority = 0);
        void SetAdditiveDelta(IDisposable channel, CameraTransformDelta delta);
    }

    /// <summary>Standard runtime control keys natively enforced by PEV.Core's IControlArbitrator.</summary>
    public static class ControlKeys
    {
        /// <summary>Double multiplier [0.05, 20] applied once before judgment interception.</summary>
        public const string JudgeScale = "judge.scale";
        public const string CameraZoom = "camera.zoom";
        public const string HudVisible = "hud.visible";
        /// <summary>Suppress new manual gameplay triggers and releases for each player simulation sample.
        /// Queued inputs, automatic advances, hold rules, raw Unity input and menus remain native.</summary>
        public const string InputLocked = "input.locked";
        public const string PlayerResponsive = "player.responsive";
        public const string NoFail = "gameplay.noFail";
        public const string StrictHolds = "gameplay.strictHolds";
        public const string InfiniteMargin = "gameplay.infiniteMargin";
        public const string HitsoundVolume = "audio.hitsoundVolume";
        public const string AudioMuted = "audio.muted";
    }

    /// <summary>Arbitrates stacked gameplay/control property overrides across multiple .event packages.</summary>
    public interface IControlArbitrator
    {
        /// <summary>Pushes a scoped runtime control override (see <see cref="ControlKeys"/>) rolled back on Dispose/Rewind.</summary>
        IDisposable SetOverride(string ownerId, string key, object value, int priority = 0);
        /// <summary>Highest priority valid request (latest wins ties), not the underlying host field.
        /// Native values are bool, double for JudgeScale, float for CameraZoom [0.05, 20] and HitsoundVolume [0, 1].</summary>
        bool TryGetEffective(string key, out object value);
        void ClearOwner(string ownerId);
    }
}

using System;
using System.Collections.Generic;
using PEV.Contracts.Storage;
using UnityEngine;

namespace PEV.Contracts.Editor
{
    public enum EditorTransactionKind
    {
        Commit = 0,
        Undo = 1,
        Redo = 2
    }

    public enum DiagnosticLevel
    {
        Info = 0,
        Warning = 1,
        Error = 2
    }

    /// <summary>Host interface for editor selection, native Undo/Redo transactions, and preview invalidation.</summary>
    public interface IEditorHost
    {
        /// <summary>Unique resource owner token assigned to this editor preview/widget scope for CameraPasses/Overlays/Signals cleanup.</summary>
        string ResourceOwnerId { get; }
        bool IsInEditor { get; }
        bool IsPlayingInEditor { get; }
        int CurrentFloor { get; }
        IReadOnlyList<IParamSnapshot> AllInstances { get; }
        IReadOnlyList<IParamSnapshot> SelectedInstances { get; }

        /// <summary>Opens a native ADOFAI SaveState transaction scope so edits participate in Ctrl+Z / Ctrl+Y.</summary>
        IDisposable BeginTransaction(string label = null);

        /// <summary>Marks editor previews dirty so active preview sessions re-sync on the next update.</summary>
        void NotifyPreviewDirty(EventUid? uid = null);

        /// <summary>Reports a user-facing diagnostic note in the editor report panel.</summary>
        void ReportDiagnostic(DiagnosticLevel level, string message);

        /// <summary>Creates a new custom event or decoration instance on the target floor.</summary>
        EventUid? CreateInstance(string eventId, int floor, IReadOnlyDictionary<string, object> initialParams = null);

        /// <summary>Deletes a live custom event or decoration instance by UID.</summary>
        bool DeleteInstance(EventUid uid);

        /// <summary>Moves a live custom event or decoration instance to another floor.</summary>
        bool MoveInstance(EventUid uid, int targetFloor);

        /// <summary>Updates the editor's active selection to the specified instance UIDs.</summary>
        void SelectInstances(IReadOnlyList<EventUid> uids);

        /// <summary>Sets the native decoration/event tag on an existing instance.</summary>
        bool SetTag(EventUid uid, string tag);

        /// <summary>Enables or disables an existing instance.</summary>
        bool SetEnabled(EventUid uid, bool enabled);

        /// <summary>Duplicates the specified instances and returns the newly allocated UIDs.</summary>
        IReadOnlyList<EventUid> DuplicateInstances(IReadOnlyList<EventUid> uids);
    }

    /// <summary>Optional package-owned custom inspector/overlay UI mounted into the editor host slot.</summary>
    public interface IInspectorWidget : IDisposable
    {
        void OnSelectionChanged(IReadOnlyList<IParamMutation> selection);
        void OnTransactionApplied(EditorTransactionKind kind);
        void OnDrawOverlayGui(Rect safeArea);
        void MountUnityUi(RectTransform hostContainer);
    }

    /// <summary>Optional package-owned editor preview controller driven while editing (outside play mode).</summary>
    public interface IEditorPreviewSession : IDisposable
    {
        void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances);
        void OnSelectionChanged(IReadOnlyList<IParamSnapshot> selection);
        void OnTransactionApplied(EditorTransactionKind kind);
        void OnEditorUpdate(float deltaTime);
        void OnEditorLateUpdate(float deltaTime);
    }
}

using System;
using System.Collections.Generic;
using PEV.Contracts.Storage;
using UnityEngine;

namespace PEV.Contracts.Game
{
    public readonly struct TileInfo
    {
        public int Floor { get; }
        public Vector3 Position { get; }
        public float EntryAngle { get; }
        public float ExitAngle { get; }
        public float Bpm { get; }
        public double TimeSeconds { get; }
        public bool IsMidspin { get; }
        public bool IsReversed { get; }

        public TileInfo(
            int floor,
            Vector3 position,
            float entryAngle,
            float exitAngle,
            float bpm,
            double timeSeconds,
            bool isMidspin,
            bool isReversed)
        {
            Floor = floor;
            Position = position;
            EntryAngle = entryAngle;
            ExitAngle = exitAngle;
            Bpm = bpm;
            TimeSeconds = timeSeconds;
            IsMidspin = isMidspin;
            IsReversed = isReversed;
        }
    }

    public readonly struct PlanetSnapshot
    {
        public int Index { get; }
        public Vector3 WorldPosition { get; }
        public Vector2 ViewportPosition { get; }
        public float Radius { get; }
        public bool IsAnchor { get; }

        public PlanetSnapshot(int index, Vector3 worldPosition, Vector2 viewportPosition, float radius, bool isAnchor)
        {
            Index = index;
            WorldPosition = worldPosition;
            ViewportPosition = viewportPosition;
            Radius = radius;
            IsAnchor = isAnchor;
        }
    }

    public readonly struct DecorationTransformInfo
    {
        public string Tag { get; }
        public EventUid Uid { get; }
        public Vector3 Position { get; }
        public Vector3 RotationEuler { get; }
        public Vector3 Scale { get; }
        public Vector3 LossyScale { get; }
        public Color Color { get; }
        /// <summary>Native decoration opacity in [0, 1], independent of the visibility switch.</summary>
        public float Opacity { get; }
        public int Depth { get; }
        public bool Visible { get; }

        public DecorationTransformInfo(
            string tag,
            EventUid uid,
            Vector3 position,
            Vector3 rotationEuler,
            Vector3 scale,
            Vector3 lossyScale,
            Color color,
            float opacity,
            int depth,
            bool visible)
        {
            Tag = tag ?? string.Empty;
            Uid = uid;
            Position = position;
            RotationEuler = rotationEuler;
            Scale = scale;
            LossyScale = lossyScale;
            Color = color;
            Opacity = opacity;
            Depth = depth;
            Visible = visible;
        }
    }

    public readonly struct PlayStatsSnapshot
    {
        public int CurrentFloor { get; }
        public int TotalFloors { get; }
        public float Progress { get; }
        /// <summary>Consecutive counted hits across all players this attempt; resets on miss, death or rewind.</summary>
        public int Combo { get; }
        public int MaxCombo { get; }
        /// <summary>v2.0 compatibility: zero if this host does not supply a score. Prefer LiveScore.</summary>
        public int Score => LiveScore.GetValueOrDefault();
        /// <summary>Live score when exposed by the host, or null when unavailable.</summary>
        public int? LiveScore { get; }
        public double Accuracy { get; }
        public double XAccuracy { get; }
        public int MissCount { get; }
        public int OverloadCount { get; }
        public bool AutoPlay { get; }
        public float SpeedTrial { get; }

        public PlayStatsSnapshot(int currentFloor, int totalFloors, float progress, int combo, int maxCombo,
            int score, double accuracy, double xAccuracy, int missCount, int overloadCount, bool autoPlay, float speedTrial)
            : this(currentFloor, totalFloors, progress, combo, maxCombo, (int?)score, accuracy, xAccuracy, missCount,
                overloadCount, autoPlay, speedTrial) { }

        public PlayStatsSnapshot(
            int currentFloor,
            int totalFloors,
            float progress,
            int combo,
            int maxCombo,
            int? score,
            double accuracy,
            double xAccuracy,
            int missCount,
            int overloadCount,
            bool autoPlay,
            float speedTrial)
        {
            CurrentFloor = currentFloor;
            TotalFloors = totalFloors;
            Progress = progress;
            Combo = combo;
            MaxCombo = maxCombo;
            LiveScore = score;
            Accuracy = accuracy;
            XAccuracy = xAccuracy;
            MissCount = missCount;
            OverloadCount = overloadCount;
            AutoPlay = autoPlay;
            SpeedTrial = speedTrial;
        }
    }

    public enum GameSignalKind
    {
        /// <summary>A counted player grade advanced a live player. TileEnter is separate.</summary>
        Hit = 0,
        /// <summary>A failed grade, including a NoFail advance; death is separately reported as Fail.</summary>
        Miss = 1,
        Beat = 2,
        TileEnter = 3,
        Checkpoint = 4,
        Fail = 5,
        Clear = 6,
        Pause = 7,
        Resume = 8,
        /// <summary>Floor is the resolved checkpoint tile (zero for a restart).</summary>
        Rewind = 9,
        /// <summary>Manual gameplay sample: queued Down or dispatched Up, not a judgment or a physical key id.</summary>
        KeyPress = 10
    }

    /// <summary>Aggregate observation across players; v2 does not correlate individual inputs and judgments.</summary>
    public readonly struct GameSignal
    {
        public GameSignalKind Kind { get; }
        public int Floor { get; }
        /// <summary>Input-calibrated song time at dispatch, in seconds.</summary>
        public double SongPositionSeconds { get; }
        public double Beat { get; }
        public string Detail { get; }
        /// <summary>Signed timing difference observed during this hit, or zero if unavailable.</summary>
        public double MarginSeconds { get; }

        public GameSignal(
            GameSignalKind kind,
            int floor,
            double songPositionSeconds,
            double beat,
            string detail = null,
            double marginSeconds = 0.0)
        {
            Kind = kind;
            Floor = floor;
            SongPositionSeconds = songPositionSeconds;
            Beat = beat;
            Detail = detail ?? string.Empty;
            MarginSeconds = marginSeconds;
        }
    }

    public interface IChartQuery
    {
        int TileCount { get; }
        float BaseBpm { get; }
        float SongOffsetMs { get; }
        bool TryGetTile(int floor, out TileInfo tile);
        double FloorToSeconds(int floor);
        double SecondsToBeats(double seconds, int referenceFloor = 0);
        double BeatsToSeconds(double beats, int referenceFloor = 0);
        int ResolveTargetFloor(int sourceFloor, string relativeTo, int offset);
    }

    public interface IConductorQuery
    {
        /// <summary>Input-calibrated conductor time (minusi), shared with IAudioHost and GameSignal.</summary>
        double SongPositionSeconds { get; }
        /// <summary>Visual-calibrated conductor time (minusv), used for drawing.</summary>
        double VisualSongPositionSeconds { get; }
        /// <summary>Unity audio DSP clock in seconds, independent of chart calibration.</summary>
        double DspTime { get; }
        double Beat { get; }
        float CurrentBpm { get; }
        float EffectivePitch { get; }
        bool HasSongStarted { get; }
        bool IsPaused { get; }
    }

    public interface IPlanetQuery
    {
        IReadOnlyList<PlanetSnapshot> GetPlanets();
    }

    public interface IPlayStateQuery
    {
        /// <summary>Unpaused gameplay, including in-chart FreeRoam. Does not imply input is accepted.</summary>
        bool IsPlaying { get; }
        bool IsPaused { get; }
        bool IsInEditor { get; }
        PlayStatsSnapshot GetStats();
    }

    public interface IDecorationQuery
    {
        bool TryGetByUid(EventUid uid, out DecorationTransformInfo info);
        IReadOnlyList<DecorationTransformInfo> FindByTag(string tag);
    }

    /// <summary>Raw Unity frame state across devices, independent of gameplay input filtering.</summary>
    public interface IInputQuery
    {
        bool AnyKeyDown { get; }
        /// <summary>Held logical keys, including mouse and any-joystick buttons; aliases count once.</summary>
        int PressedKeyCount { get; }
        bool IsKeyDown(KeyCode key);
        bool IsKeyHeld(KeyCode key);
    }

    public interface IGameSignals
    {
        /// <summary>v2.0 entry points. The host infers the owner from the current package callback.</summary>
        IDisposable Subscribe(GameSignalKind kind, Action<GameSignal> handler);
        IDisposable SubscribeAll(Action<GameSignal> handler);
        IDisposable Subscribe(string ownerId, GameSignalKind kind, Action<GameSignal> handler);
        IDisposable SubscribeAll(string ownerId, Action<GameSignal> handler);
    }

    public interface IGameMutator
    {
        bool TriggerNativeEvent(string eventTypeName, int floor, IReadOnlyDictionary<string, object> properties);
        bool SetDecorationTransform(string tag, Vector3? position = null, Vector3? rotation = null, Vector3? scale = null, float? opacity = null, bool? visible = null);
        bool SetDecorationTransformByUid(EventUid uid, Vector3? position = null, Vector3? rotation = null, Vector3? scale = null, float? opacity = null, bool? visible = null);
        IDisposable CreateHudText(string text, Vector2 normalizedPosition, int fontSize, Color color);
    }

    /// <summary>Mutable pre-judgment/post-judgment interception payload allowing events to inspect timing and override hit margin.</summary>
    public sealed class JudgmentRequest
    {
        public int Floor { get; }
        public double TimeDiffSeconds { get; }
        public bool IsAngleApproximation { get; }
        public float FloorBpm { get; }
        public float ConductorPitch { get; }
        /// <summary>Includes the control multiplier. A positive finite change recomputes the same native
        /// judgment with its original difficulty unless OverrideMargin is supplied.</summary>
        public double MarginScale { get; set; }
        public string NativeMargin { get; internal set; }
        public string OverrideMargin { get; set; }

        public JudgmentRequest(
            int floor,
            double timeDiffSeconds,
            float floorBpm,
            float conductorPitch,
            double marginScale,
            string nativeMargin,
            bool isAngleApproximation = false)
        {
            Floor = floor;
            TimeDiffSeconds = timeDiffSeconds;
            IsAngleApproximation = isAngleApproximation;
            FloorBpm = floorBpm;
            ConductorPitch = conductorPitch;
            MarginScale = marginScale;
            NativeMargin = nativeMargin ?? string.Empty;
        }
    }

    /// <summary>Priority-ordered pre/post judgment interceptor scoped by owner.</summary>
    public interface IJudgmentInterceptor
    {
        IDisposable Register(string ownerId, Action<JudgmentRequest> handler, int priority = 0);
    }

    public interface IChartCompiler
    {
        /// <summary>Injects a validated native ADOFAI event onto a tile before the level compiles its timeline.</summary>
        bool EmitNativeEvent(int floor, string eventTypeName, IReadOnlyDictionary<string, object> properties, out string error);
    }

    public interface IGameBridge
    {
        IChartQuery Chart { get; }
        IConductorQuery Clock { get; }
        IPlanetQuery Planets { get; }
        IPlayStateQuery PlayState { get; }
        IDecorationQuery Decorations { get; }
        IInputQuery Input { get; }
        IGameSignals Signals { get; }
        IJudgmentInterceptor Judgment { get; }
        IGameMutator Mutator { get; }
    }
}

using System;
using System.Collections.Generic;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Output;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;

namespace PEV.Contracts.Lifecycle
{
    /// <summary>Root service container passed to every initialized native .event module.</summary>
    public interface ICoreServices
    {
        string CoreVersion { get; }
        int ContractVersion { get; }
        string HostGameVersion { get; }
        IReadOnlyCollection<string> Capabilities { get; }
        bool HasCapability(string capabilityName);

        /// <summary>Queries an optional service provided by this host. Not a package-to-package registry.</summary>
        bool TryGetExtension<T>(out T extension) where T : class;

        IGameBridge Game { get; }
        IDecorationVisualHost DecorationVisuals { get; }
        ICameraPassHost CameraPasses { get; }
        ICameraArbitrator CameraArbitrator { get; }
        IAudioHost Audio { get; }
        IOverlayHost Overlays { get; }
        IControlArbitrator Controls { get; }
        IEditorHost Editor { get; }
    }

    /// <summary>Metadata about the current live gameplay/playtest or compile-only session.</summary>
    public interface IRuntimeSession
    {
        /// <summary>Unique per-runtime-instance resource owner token. Pass this to host APIs so disposal/fault rollback is strictly scoped to this runtime instance.</summary>
        string ResourceOwnerId { get; }
        bool IsCompileOnly { get; }
        bool IsEditorPlaytest { get; }
        int StartFloor { get; }
        IReadOnlyList<IParamSnapshot> PackageInstances { get; }
    }

    public readonly struct FrameContext
    {
        public double SongPositionSeconds { get; }
        public double DspTime { get; }
        public double Beat { get; }
        public float DeltaTime { get; }
        public float UnscaledDeltaTime { get; }
        public int CurrentFloor { get; }
        public float EffectiveBpm { get; }
        public float EffectivePitch { get; }
        public bool IsPaused { get; }

        public FrameContext(
            double songPositionSeconds,
            double dspTime,
            double beat,
            float deltaTime,
            float unscaledDeltaTime,
            int currentFloor,
            float effectiveBpm,
            float effectivePitch,
            bool isPaused)
        {
            SongPositionSeconds = songPositionSeconds;
            DspTime = dspTime;
            Beat = beat;
            DeltaTime = deltaTime;
            UnscaledDeltaTime = unscaledDeltaTime;
            CurrentFloor = currentFloor;
            EffectiveBpm = effectiveBpm;
            EffectivePitch = effectivePitch;
            IsPaused = isPaused;
        }
    }

    public readonly struct TriggerContext
    {
        public int Floor { get; }
        public double SongPositionSeconds { get; }
        public double TriggerTimeSeconds { get; }
        public double Beat { get; }
        public float EffectiveBpm { get; }
        public float EffectivePitch { get; }
        public bool IsStartReplay { get; }

        public TriggerContext(
            int floor,
            double songPositionSeconds,
            double triggerTimeSeconds,
            double beat,
            float effectiveBpm,
            float effectivePitch,
            bool isStartReplay)
        {
            Floor = floor;
            SongPositionSeconds = songPositionSeconds;
            TriggerTimeSeconds = triggerTimeSeconds;
            Beat = beat;
            EffectiveBpm = effectiveBpm;
            EffectivePitch = effectivePitch;
            IsStartReplay = isStartReplay;
        }
    }

    public enum RewindReason
    {
        ExitPlayMode = 0,
        Restart = 1,
        CheckpointRewind = 2
    }

    public readonly struct RewindContext
    {
        public int TargetFloor { get; }
        public bool IsRestart { get; }
        public RewindReason Reason { get; }

        public RewindContext(int targetFloor, bool isRestart) : this(targetFloor, isRestart, null) { }

        public RewindContext(int targetFloor, bool isRestart, RewindReason? reason)
        {
            TargetFloor = targetFloor;
            IsRestart = isRestart;
            Reason = reason ?? (isRestart ? RewindReason.Restart : RewindReason.ExitPlayMode);
        }
    }

    /// <summary>Per-play-session runtime instance created by an IPevEventModule.</summary>
    public interface IEventRuntime : IDisposable
    {
        void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances);
        void OnSessionStart(IReadOnlyList<IParamSnapshot> instances);
        void OnTrigger(IParamSnapshot instance, TriggerContext ctx);
        void OnFrameUpdate(FrameContext ctx);
        void OnLateUpdate(FrameContext ctx);
        void OnPauseChanged(bool paused);
        void OnRewind(RewindContext ctx);
    }

    /// <summary>Entry point implemented by a native .event package's managed assembly.</summary>
    public interface IPevEventModule : IDisposable
    {
        void Initialize(IPackageContext package, ICoreServices core);
        IEventRuntime CreateRuntime(IRuntimeSession session);
        IEditorPreviewSession CreateEditorPreview(IEditorHost editor);
        IInspectorWidget CreateInspectorWidget(IEditorHost editor);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using PEV.Contracts.Lifecycle;

[assembly: InternalsVisibleTo("PEV.Core")]
[assembly: InternalsVisibleTo("PEV.Host.ADOFAI")]

namespace PEV.Contracts.Objects
{
    /// <summary>An external file, relative to the owning chart. SHA-256 covers its bytes.</summary>
    public sealed class ObjectAsset
    {
        public string Path { get; }
        public bool Required { get; }
        public string Sha256 { get; }

        public ObjectAsset(string path, bool required, string sha256)
        {
            Path = path;
            Required = required;
            Sha256 = sha256;
        }
    }

    /// <summary>One immutable record. The module alone interprets Payload. A copy needs a new UID.</summary>
    public sealed class ChartObject
    {
        public string Uid { get; }
        public int Version { get; }
        public string Payload { get; }
        public IReadOnlyList<ObjectAsset> Assets { get; }

        public ChartObject(string uid, int version, string payload, IReadOnlyList<ObjectAsset> assets)
        {
            Uid = uid;
            Version = version;
            Payload = payload;
            Assets = Array.AsReadOnly((assets ?? throw new ArgumentNullException(nameof(assets))).ToArray());
        }
    }

    /// <summary>One type in one open document. Main thread only. Replaced on undo, redo and chart change.</summary>
    public interface IObjectSession
    {
        string TypeKey { get; }
        string ChartDirectory { get; }
        string ResourceOwnerId { get; }
        ICoreServices Services { get; }
        bool CanEdit { get; }
        long Revision { get; }
        IReadOnlyList<ChartObject> Records { get; }

        /// <summary>Atomically replace only this type's records. Use the revision observed when editing began.</summary>
        bool TryCommit(long expectedRevision, IReadOnlyList<ChartObject> records, out string error);
    }

    /// <summary>Process registrations for separately installed UMM modules. No module is loaded from chart data.</summary>
    public static class ObjectModules
    {
        internal static Func<string, Func<IObjectSession, IDisposable>, IDisposable> RegisterWithHost;

        /// <summary>
        /// Register "UMM-mod-id/local-type" from the installed mod's assembly, after PEV.Core loads.
        /// Return a per-document disposable from open. Keep and dispose the registration when disabling the mod.
        /// Duplicate registrations suspend the type until the conflict is resolved.
        /// </summary>
        public static IDisposable Register(string typeKey, Func<IObjectSession, IDisposable> open)
        {
            if (open == null) throw new ArgumentNullException(nameof(open));
            var register = RegisterWithHost ?? throw new InvalidOperationException("PEV.Core is not active");
            return register(typeKey, open);
        }
    }
}

using System;
using PEV.Contracts.Storage;
using UnityEngine;

namespace PEV.Contracts.Output
{
    /// <summary>Live Unity handle to a native AddDecoration object backing a custom decoration event.</summary>
    public readonly struct DecorationVisualHandle
    {
        public EventUid Uid { get; }
        public GameObject GameObject { get; }
        public Transform Transform { get; }
        public SpriteRenderer NativeRenderer { get; }
        public int SortingLayerId { get; }
        public int SortingOrder { get; }
        public int Depth { get; }
        public bool IsActive { get; }
        /// <summary>Native visibility, hierarchy and transform state; not an occlusion test.</summary>
        public bool IsVisible { get; }
        public Color Tint { get; }
        /// <summary>Native decoration opacity in [0, 1].</summary>
        public float Opacity { get; }

        public DecorationVisualHandle(
            EventUid uid,
            GameObject gameObject,
            Transform transform,
            SpriteRenderer nativeRenderer,
            int sortingLayerId,
            int sortingOrder,
            int depth,
            bool isActive,
            bool isVisible,
            Color tint,
            float opacity)
        {
            Uid = uid;
            GameObject = gameObject;
            Transform = transform;
            NativeRenderer = nativeRenderer;
            SortingLayerId = sortingLayerId;
            SortingOrder = sortingOrder;
            Depth = depth;
            IsActive = isActive;
            IsVisible = isVisible;
            Tint = tint;
            Opacity = opacity;
        }
    }

    /// <summary>Host interface exposing native decoration GameObjects and viewport projection without any effect semantics.</summary>
    public interface IDecorationVisualHost
    {
        bool TryGetVisual(EventUid uid, out DecorationVisualHandle handle);
        bool TryProjectViewportRect(EventUid uid, Camera camera, out Rect viewportRect);
        Camera MainCamera { get; }
        Camera UiCamera { get; }
    }

    /// <summary>Relative order inside PEV's OnRenderImage only. Other post effects run in Unity's order.</summary>
    public enum CameraPassStage
    {
        BeforePost = 0,
        AfterPost = 100,
        Overlay = 200
    }

    public enum CameraTargetKind
    {
        Main = 0,
        Ui = 1
    }

    public readonly struct CameraPassDescriptor
    {
        public string OwnerId { get; }
        public string PassName { get; }
        public CameraTargetKind Target { get; }
        public CameraPassStage Stage { get; }
        public int Order { get; }

        public CameraPassDescriptor(
            string ownerId,
            string passName,
            CameraTargetKind target = CameraTargetKind.Main,
            CameraPassStage stage = CameraPassStage.AfterPost,
            int order = 0)
        {
            OwnerId = ownerId ?? string.Empty;
            PassName = passName ?? string.Empty;
            Target = target;
            Stage = stage;
            Order = order;
        }
    }

    public readonly struct CameraPassContext
    {
        public Camera Camera { get; }
        public int Width { get; }
        public int Height { get; }
        public bool IsEditorPreview { get; }

        public CameraPassContext(Camera camera, int width, int height, bool isEditorPreview)
        {
            Camera = camera;
            Width = width;
            Height = height;
            IsEditorPreview = isEditorPreview;
        }
    }

    /// <summary>Generic camera render-pass host. Orders and isolates passes; knows zero shader/effect semantics.</summary>
    public interface ICameraPassHost
    {
        /// <summary>Runs by stage, order, then registration sequence per image. Disposing before a pass
        /// starts skips it immediately; new registrations begin on the next image.</summary>
        IDisposable RegisterPass(
            CameraPassDescriptor descriptor,
            Action<RenderTexture, RenderTexture, CameraPassContext> render);
    }

    /// <summary>Managed audio channel automatically paused, rewound, and disposed with the chart session.</summary>
    public interface IManagedAudioChannel : IDisposable
    {
        string Name { get; }
        AudioSource Source { get; }
        float Volume { get; set; }
        float Pitch { get; set; }
        bool FollowSongPitch { get; set; }
        bool Mute { get; set; }
        void SyncToSongTime(double clipTimeSeconds, double maxDriftSeconds = 0.06);
    }

    /// <summary>Audio and DSP bridge synchronized with ADOFAI's scrConductor.</summary>
    public interface IAudioHost
    {
        /// <summary>Conductor's DSP timestamp at song zero, in Unity DSP seconds.</summary>
        double SongDspZeroTime { get; }
        /// <summary>Unity DSP clock in seconds, before pitch and calibration.</summary>
        double CurrentDspTime { get; }
        /// <summary>Input-calibrated song seconds (minusi), matching IConductorQuery.SongPositionSeconds.</summary>
        double SongPositionSeconds { get; }
        float EffectivePitch { get; }
        bool IsSongPlaying { get; }
        bool IsPaused { get; }

        void GetSongSpectrum(float[] samples, FFTWindow window = FFTWindow.BlackmanHarris);
        IManagedAudioChannel CreateChannel(string ownerId, string channelName);

        /// <summary>Multiplies live native volume by the minimum requested gain (0..1), regardless of priority.
        /// The request survives rewind until disposed or the owning session ends.</summary>
        IDisposable RequestSongDuck(string ownerId, float gainMultiplier, int priority = 0);
    }

    /// <summary>Generic screen-space overlay canvas host.</summary>
    public interface IOverlayHost
    {
        Canvas GetOrCreateCanvas(int sortingOrder);
        GameObject CreateOverlayRoot(string ownerId, string name, int sortingOrder);
    }
}

using System;
using System.IO;
using UnityEngine;

namespace PEV.Contracts.Packages
{
    /// <summary>Texture decoding options for package-embedded image assets.</summary>
    public struct TextureLoadOptions
    {
        public TextureWrapMode WrapMode;
        public FilterMode FilterMode;
        public bool Linear;
        public bool FlipY;
        public bool Readable;
    }

    /// <summary>Read-only virtual filesystem for assets embedded inside one self-contained .event package.</summary>
    public interface IVirtualAssets
    {
        bool Exists(string packageRelativePath);
        byte[] ReadAllBytes(string packageRelativePath);
        string ReadAllText(string packageRelativePath);
        Stream OpenRead(string packageRelativePath);
        AssetBundle LoadAssetBundle(string packageRelativePath);
        Texture2D LoadTexture(string packageRelativePath, TextureLoadOptions options = default);
    }

    /// <summary>v2 manifests and the built-in settings panel declare booleans. String and float
    /// accessors read optional pre-existing values; they do not imply editable controls.</summary>
    public interface IModSettings
    {
        bool GetBool(string name, bool fallback = false);
        string GetString(string name, string fallback = "");
        float GetFloat(string name, float fallback = 0f);
        int Revision { get; }
    }

    /// <summary>Scoped logger owned by the host micro-core.</summary>
    public interface IPackageLogger
    {
        void Info(string message);
        void Warn(string message);
        void Error(string message, Exception exception = null);
    }

    /// <summary>Identity, paths, virtual assets, and settings for one self-contained .event package.</summary>
    public interface IPackageContext
    {
        string PackageId { get; }
        string Version { get; }
        string PackageFileName { get; }
        string PackageFullPath { get; }
        string AssemblySha256 { get; }
        string ChartDirectory { get; }
        string CacheDirectory { get; }
        IVirtualAssets Assets { get; }
        IModSettings Settings { get; }
        IPackageLogger Log { get; }

        /// <summary>Resolves a safe chart-relative asset path next to level.adofai.</summary>
        string ResolveChartFile(string relativePath);
    }
}

using System;
using System.Collections.Generic;

namespace PEV.Contracts.Storage
{
    /// <summary>Stable globally-unique identity bound to one chart event or decoration instance.</summary>
    public readonly struct EventUid : IEquatable<EventUid>
    {
        public string Value { get; }
        public bool IsValid => !string.IsNullOrEmpty(Value);

        public EventUid(string value)
        {
            Value = value ?? string.Empty;
        }

        public bool Equals(EventUid other) => string.Equals(Value, other.Value, StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is EventUid other && Equals(other);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value ?? string.Empty);
        public override string ToString() => Value ?? string.Empty;

        public static bool operator ==(EventUid left, EventUid right) => left.Equals(right);
        public static bool operator !=(EventUid left, EventUid right) => !left.Equals(right);
        public static implicit operator string(EventUid uid) => uid.Value ?? string.Empty;
    }

    /// <summary>Kind of host carrier an event entry uses inside ADOFAI.</summary>
    public enum EventKind
    {
        Action = 0,
        Decoration = 1
    }

    /// <summary>Immutable read-only snapshot of one event or decoration instance's parameters and carrier metadata.</summary>
    public interface IParamSnapshot
    {
        EventUid Uid { get; }
        string EventId { get; }
        string PackageId { get; }
        string Version { get; }
        EventKind Kind { get; }
        int? Floor { get; }
        bool Enabled { get; }
        string Tag { get; }
        IReadOnlyDictionary<string, object> Raw { get; }

        bool Has(string name);
        T Get<T>(string name, T fallback = default);
        string GetString(string name, string fallback = "");
        double GetDouble(string name, double fallback = 0.0);
        float GetFloat(string name, float fallback = 0f);
        int GetInt(string name, int fallback = 0);
        bool GetBool(string name, bool fallback = false);
    }

    /// <summary>Mutable view of one live instance inside an editor session. Rejects stale or invalid writes.</summary>
    public interface IParamMutation : IParamSnapshot
    {
        bool IsAlive { get; }

        /// <summary>Updates a parameter value on the live instance and refreshes its carrier payload. Throws if stale or invalid.</summary>
        void Set(string name, object value);

        /// <summary>Attempts to update a parameter value without throwing on validation failure.</summary>
        bool TrySet(string name, object value, out string error);
    }

    /// <summary>Optional interface implemented by native modules that support explicit parameter schema migration across versions.</summary>
    public interface IPackageMigrator
    {
        bool CanMigrate(string eventId, string fromVersion, string toVersion);
        bool TryMigrate(string eventId, string fromVersion, string toVersion, IDictionary<string, object> parameters, out string error);
    }

    /// <summary>Describes an external chart-local asset explicitly requested for chart export by an event package.</summary>
    public readonly struct ExportAssetRequest
    {
        public string RelativePath { get; }
        public bool Required { get; }

        public ExportAssetRequest(string relativePath, bool required = true)
        {
            RelativePath = relativePath ?? string.Empty;
            Required = required;
        }
    }

    /// <summary>Optional interface implemented by native modules to declare external chart assets required during export.</summary>
    public interface IExportAssetProvider
    {
        /// <summary>An empty list confirms no sidecars. Null or an exception aborts this export.</summary>
        IReadOnlyList<ExportAssetRequest> CollectExportAssets(IReadOnlyList<IParamSnapshot> instances);
    }
}
```

---

<a id="section-5-studio-workflow"></a>

# PEV Studio (3.0.0) — MCP & Visual Graph Authoring Protocol

PEV Studio `3.0.0` LTS is the companion MCP server and in-game F8 editor mod for authoring, statically validating, previewing graphs, and packing `.event` archives without touching ADOFAI's live chart file. The MCP server exposes 15 tools, 2 prompts and 6 resources and never executes package JavaScript.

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
   - Call `validate({ name })` — checks manifest schema 2 rules, JS syntax, AND static zero-execution `pev.*` API usage (blocks nonexistent `pev.*` calls, unsupported native actions/properties, and warns on control key / callback typos). Must have zero `severity: "error"` diagnostics. `Enum:` parameters are verified only against a local host enum catalog explicitly configured via `PEV_HOST_ENUMS_PATH` in the MCP server environment; no catalog is bundled or auto-discovered, and without one `Enum:` checks fail closed as unverifiable while non-Enum checks still run.
   - For graph-backed events, call `simulate_graph` (numeric frame check) and `compile_graph` (inspect generated JS).
   - `simulate_script` is **not provided in v3.0.0 LTS (the 15-tool MCP surface does not ship it)**: the MCP server never executes package JavaScript, and there is no Node `vm` script-simulation tool, opt-in switch, or environment variable that enables one. Do not call or request it. Use static `validate` checks and `simulate_graph` (numeric visual graph preview only); runtime script behavior and real Jint timing still require an in-game playtest.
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

# PEV 3.0.0 LTS — Minimal Templates & Top 14 Pitfalls

Templates target the released PEV v3.0.0 LTS (2027-01-02). Studio/MCP never executes package JavaScript: there is no `simulate_script` tool, no Node `vm` script-simulation tool and no opt-in environment variable. Runtime behavior must be verified by an in-game playtest.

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

## 3. Top 14 Pitfalls to Avoid (v3.0.0 LTS Release Checklist)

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

> **v3.0.0 LTS boundaries:** no script simulation exists (MCP never executes package JS; no Node `vm` tool or opt-in); TrustGate is first-use SHA-256 TOFU over `runtime/**/*.dll` only and revocation takes full effect on the next load/restart (loaded assemblies cannot be unloaded mid-session); official BlackHole/Video/NoiseField hide the native fields listed in the overview because their custom renderers do not implement them; static `Enum:` validation requires a user-generated local host enum catalog passed via `PEV_HOST_ENUMS_PATH` or `--host-enums`; script aggregate limits are 256 MiB / at most 8 concurrent engines and 2000 ms CPU per rolling 5000 ms window.
