import { readFileSync } from 'node:fs'
import { catalog } from './graph.js'

export const CORE_VERSION = '3.0.0'
export const CONTRACT_VERSION = 2
export const MANIFEST_SCHEMA = 2
export const STUDIO_VERSION = '3.0.0'

export type SpecTopic =
  | 'overview'
  | 'manifest'
  | 'script-api'
  | 'native-contracts'
  | 'studio-workflow'
  | 'cookbook'

export const SPEC_TOPICS: readonly SpecTopic[] = [
  'overview',
  'manifest',
  'script-api',
  'native-contracts',
  'studio-workflow',
  'cookbook',
] as const

export interface CapabilitySpec {
  id: string
  scriptAllowed: boolean
  editorOnly: boolean
  summary: string
}

export const CAPABILITIES: readonly CapabilitySpec[] = [
  { id: 'storage.v2', scriptAllowed: true, editorOnly: false, summary: 'Schema 2 manifests, pev3: tag carriers on AddDecoration/AddParticle/AddText/AddObject, and pev.packages chart dependency locking.' },
  { id: 'objects.v1', scriptAllowed: false, editorOnly: false, summary: 'Process-level non-event ChartObject document storage (ObjectModules.Register) for standalone UMM mods.' },
  { id: 'storage.lossless-placeholder', scriptAllowed: true, editorOnly: false, summary: 'Missing/untrusted packages preserve raw parameters and original carrier bodies without data loss.' },
  { id: 'storage.clipboard-cross-chart', scriptAllowed: true, editorOnly: false, summary: 'Cross-chart copy/paste retains event parameters and allocates fresh unique UIDs.' },
  { id: 'trust.sha256-immutable', scriptAllowed: false, editorOnly: false, summary: 'Native runtime/*.dll bytes are fingerprinted with SHA-256 and require one-time user trust approval.' },
  { id: 'control.arbitrator', scriptAllowed: false, editorOnly: false, summary: 'Priority-stacked gameplay/camera/audio/HUD control overrides (IControlArbitrator) with automatic rollback.' },
  { id: 'judgment.interceptor', scriptAllowed: false, editorOnly: false, summary: 'Priority-ordered hit judgment observation and margin scaling/override (IJudgmentInterceptor).' },
  { id: 'editor.structural-ops', scriptAllowed: false, editorOnly: true, summary: 'Editor CRUD helpers (create/delete/move/duplicate/select/tag/enable) inside Undo/Redo transactions.' },
  { id: 'editor.ugui-slot', scriptAllowed: false, editorOnly: true, summary: 'Native UGUI inspector slot (IInspectorWidget.MountUnityUi) inside ADOFAI level event panel.' },
  { id: 'export.asset-provider', scriptAllowed: false, editorOnly: true, summary: 'Native IExportAssetProvider sidecar asset declaration during chart export.' },
  { id: 'migration.v2', scriptAllowed: false, editorOnly: false, summary: 'Explicit version/parameter migration hook (IPackageMigrator) when package schemas evolve.' },
  { id: 'runtime.hybrid', scriptAllowed: false, editorOnly: false, summary: 'Combined tier: "hybrid" packages running both Jint JS script and native C# IPevEventModule.' },
  { id: 'runtime.stable-floor-order', scriptAllowed: true, editorOnly: false, summary: 'Deterministic same-floor event dispatch order matching chart order.' },
  { id: 'camera.pass-stages', scriptAllowed: false, editorOnly: false, summary: 'Ordered camera OnRenderImage post-processing stages (BeforePost / AfterPost / Overlay).' },
] as const

export const SCRIPT_CAPABILITIES: readonly string[] = CAPABILITIES
  .filter(c => c.scriptAllowed)
  .map(c => c.id)

export interface ControlKeySpec {
  key: string
  constant: string
  type: 'double' | 'float' | 'bool'
  range?: string
  summary: string
}

export const CONTROL_KEYS: readonly ControlKeySpec[] = [
  { key: 'judge.scale', constant: 'ControlKeys.JudgeScale', type: 'double', range: '[0.05, 20]', summary: 'Hit judgment timing window multiplier applied once before judgment interception.' },
  { key: 'camera.zoom', constant: 'ControlKeys.CameraZoom', type: 'float', range: '[0.05, 20]', summary: 'Multiplicative camera zoom override arbitrated by highest priority.' },
  { key: 'hud.visible', constant: 'ControlKeys.HudVisible', type: 'bool', summary: 'Toggles gameplay UI canvas visibility (suppressed while editing in editor).' },
  { key: 'input.locked', constant: 'ControlKeys.InputLocked', type: 'bool', summary: 'Suppresses new manual player key triggers/releases during simulation ticks; menus and auto remain native.' },
  { key: 'player.responsive', constant: 'ControlKeys.PlayerResponsive', type: 'bool', summary: 'Overrides scrPlayer.responsive while preserving native LockInput/UnlockInput baselines.' },
  { key: 'gameplay.noFail', constant: 'ControlKeys.NoFail', type: 'bool', summary: 'Overrides scrController.noFail for the active override scope.' },
  { key: 'gameplay.strictHolds', constant: 'ControlKeys.StrictHolds', type: 'bool', summary: 'Overrides scrController.strictHolds.' },
  { key: 'gameplay.infiniteMargin', constant: 'ControlKeys.InfiniteMargin', type: 'bool', summary: 'Overrides scrController.noFailInfiniteMargin.' },
  { key: 'audio.hitsoundVolume', constant: 'ControlKeys.HitsoundVolume', type: 'float', range: '[0, 1]', summary: 'Overrides scrConductor.hitSoundVolume.' },
  { key: 'audio.muted', constant: 'ControlKeys.AudioMuted', type: 'bool', summary: 'Mutes or unmutes scrConductor.song AudioSource.' },
] as const

export interface NativeActionSpec {
  type: string
  compilePhase: boolean
  livePhase: boolean
  properties: readonly string[]
  compileOnlyProperties: readonly string[]
  constraints: string
}

export const NATIVE_ACTIONS: readonly NativeActionSpec[] = [
  {
    type: 'Flash',
    compilePhase: true,
    livePhase: true,
    properties: ['duration', 'ease', 'plane', 'startColor', 'endColor', 'startOpacity', 'endOpacity'],
    compileOnlyProperties: ['angleOffset', 'eventTag'],
    constraints: 'duration in [0, 4096]; startOpacity/endOpacity in [0, 100]; colors are 6- or 8-hex strings without leading # (or valid hex coerced); plane is Foreground or Background; ease is ADOFAI Ease enum name. Live trigger rejects angleOffset and eventTag.',
  },
  {
    type: 'Bloom',
    compilePhase: true,
    livePhase: true,
    properties: ['duration', 'ease', 'enabled', 'threshold', 'intensity', 'color'],
    compileOnlyProperties: ['angleOffset', 'eventTag'],
    constraints: 'duration in [0, 4096]; threshold/intensity in [0, 100]; enabled is Bool; color is 6- or 8-hex string. Live trigger rejects angleOffset and eventTag.',
  },
  {
    type: 'SetConditionalEvents',
    compilePhase: true,
    livePhase: false,
    properties: ['*Tag (any native ADOFAI conditional tag property ending in "Tag", e.g. perfectTag, hitTag, barelyTag, missTag, lossTag, onCheckpointTag)'],
    compileOnlyProperties: [],
    constraints: 'Compile phase only (onCompile / OnCompileChart). At most one SetConditionalEvents per floor (duplicate floor rejects the package compile batch). Never allowed on a floor that has RepeatEvents.',
  },
] as const

export const CATEGORIES: readonly string[] = [
  'Gameplay',
  'TrackFx',
  'DecorationFx',
  'VisualFx',
  'FxModifiers',
  'Conveniences',
  'Jank',
] as const

export interface ParamTypeSpec {
  type: string
  defaultFormat: string
  notes: string
}

export const PARAM_TYPES: readonly ParamTypeSpec[] = [
  { type: 'Float', defaultFormat: 'finite number (e.g. 1.5)', notes: 'Supports min, max, unit (e.g. "beats", "s", "°", "%"). Required type if parameter is named "angleOffset" on kind:"action".' },
  { type: 'Int', defaultFormat: '32-bit integer (e.g. 8)', notes: 'Supports min, max, unit.' },
  { type: 'Rating', defaultFormat: 'finite number convertible to Int32 (e.g. 4)', notes: 'ADOFAI star/rating slider; default must fit Single and host Convert.ToInt32; min/max must be exact Int32.' },
  { type: 'Bool', defaultFormat: 'boolean (true / false)', notes: 'Checkbox; showIf/hideIf comparison must be exactly "true", "false" or "Enabled" (JSON booleans normalize to "true"/"false").' },
  { type: 'String', defaultFormat: 'string (e.g. "")', notes: 'Single-line text. Required type if parameter is named "tag". Optional fileKind marks chart-relative export asset.' },
  { type: 'LongString', defaultFormat: 'string (e.g. "")', notes: 'Multi-line text box. Runtime translates this to ADOFAI\'s real "Text" PropertyInfo key; legacy manifests may still spell it "Text".' },
  { type: 'Color', defaultFormat: '6- or 8-digit hex string (e.g. "ff5454", optional "#")', notes: 'Native ADOFAI color picker; 8-digit includes alpha.' },
  { type: 'Choice', defaultFormat: 'string matching one option key verbatim', notes: 'Generates a native ADOFAI dropdown enum. Requires 1..64 unique option keys matching /^[A-Za-z_][A-Za-z0-9_]{0,63}$/ (not "value__") and a default matching one key exactly; min/max are rejected. Options may be strings or { value, label: { en, "zh-CN" } }; a present non-null object value must be a string (Core/pack ignore null/missing/empty entries; Studio reports them as errors). Generated dropdown types are cached by options (INCLUDING ORDER)+labels for the whole editor process with a hard budget of 4096 distinct types; before publish each chart reserves the remaining budget per package and isolates a package that does not fit without consuming slots, so earlier packages can exhaust the budget until editor restart.' },
  { type: 'Enum:<Name>', defaultFormat: 'exact enum member name or defined integer (e.g. "OutQuad")', notes: 'Binds to a loaded native CLR enum such as Enum:Ease (aliases Ease/ParticleArcMode, full names or assembly-qualified names). Unknown types/non-enums/undefined members are rejected; numeric strings and combinations are rejected. Default may be omitted only when 0 is a defined member. Core accepts an unparseable assembly-qualified legacy type only when options/default form a valid fallback Choice. Studio/pack can validate Enum types only against an explicitly configured local host enum catalog generated from the local game installation with tools/HostEnumCatalog (source bundled inside PEV.Studio/tools/HostEnumCatalog/ with zero game data, or in the repository root; pass the output via PEV_HOST_ENUMS_PATH, or pack_event --host-enums); no catalog is bundled, committed or auto-discovered. Without one, Enum: parameters fail closed as unverifiable while non-Enum types still validate. With a local r152 raw-metadata catalog of all 182 Managed DLLs (a superset of assemblies actually loaded at runtime), unqualified simple names other than Ease/ParticleArcMode/DecPlacementType/LevelEventType/TileRelativeTo/DayOfWeek must be qualified, and a full name present in more than one assembly also requires an assembly qualifier. Custom/not-yet-loaded assemblies are not runtime-equivalent.' },
  { type: 'Tile', defaultFormat: '[intOffset, "Start" \\| "ThisTile" \\| "End"]', notes: 'Native ADOFAI tile selector; direction is case-sensitive, min/max must be exact Int32, and resolve with resolveTargetFloor(inst.floor, ref[1], ref[0]).' },
  { type: 'Vector2', defaultFormat: '[x, y] finite numbers', notes: '2D vector input.' },
  { type: 'FloatPair', defaultFormat: '[a, b] finite numbers', notes: 'Two-float pair input (e.g. width/height). Default is REQUIRED (host Validate dereferences it on NaN); min/max must be finite Single-range numbers.' },
  { type: 'File', defaultFormat: 'chart-relative safe path or ""', notes: 'Native file picker; automatically collected during chart export. fileKind (e.g. "Video", "Image", "Audio") is optional; omitted defaults to "Audio".' },
  { type: 'Note', defaultFormat: 'none (use "text": { en, "zh-CN" })', notes: 'Read-only localized informational banner inside the inspector; stores no runtime value.' },
] as const

export const RESERVED_PARAMS: readonly string[] = [
  'eventType', 'floor', 'active', 'visible', 'locked', 'selectTarget', '__pevUid',
] as const

export const RESERVED_DECORATION_PARAMS: readonly string[] = [
  ...RESERVED_PARAMS, 'decorationImage', 'maskingTarget',
] as const

export const DECORATION_PASSTHROUGH_PARAMS: readonly string[] = [
  'position', 'relativeTo', 'pivotOffset', 'rotation', 'lockRotation', 'scale', 'lockScale',
  'tile', 'color', 'opacity', 'depth', 'parallax', 'parallaxOffset', 'tag',
  'hitbox', 'hitboxEventTag', 'failHitboxType', 'failHitboxScale', 'failHitboxOffset', 'failHitboxRotation',
] as const

export const SANDBOX_LIMITS = {
  maxMemoryBytes: 32 * 1024 * 1024,
  maxArraySize: 65536,
  maxStatementsPerCall: 200_000,
  coldStartBudgetMs: 400,
  lifecycleBudgetMs: 150,
  warmupCallBudgetMs: 400,
  frameBudgetMs: 25,
  regexTimeoutMs: 200,
  recursionLimit: 64,
  maxJsonBytes: 1024 * 1024,
  maxJsonDepth: 32,
  maxOverlayBoxes: 64,
  maxDecoQuads: 256,
  maxCompileEmits: 512,
  maxChartCompileRows: 8192,
  maxControlKeys: 128,
  maxKeyLength: 256,
  maxShaderKeys: 32,
  maxLiveEngines: 32,
  maxPackageEntries: 4096,
  maxPackageMiB: 128,
  maxManifestMiB: 2,
  maxScriptMiB: 4,
  maxIconMiB: 8,
  maxAssemblyMiB: 64,
  maxRuntimeDlls: 64,
} as const

export const SCRIPT_CALLBACKS: readonly { name: string; phase: string; budgetMs: number; signature: string; notes: string }[] = [
  { name: 'onCompile', phase: 'Chart compile', budgetMs: 150, signature: 'onCompile(instances)', notes: 'Runs in an isolated compileOnly sandbox before timeline build. Only pev.native.emitCompile, pev.chart.*, pev.clock(), pev.log() are usable; Writable APIs are no-ops. Any rejected emit rolls back the package compile batch.' },
  { name: 'onStart', phase: 'Session start', budgetMs: 150, signature: 'onStart(instances)', notes: 'Called once when gameplay/playtest begins. Reset transient state here. For kind:"decoration" scripts, inspect instances here because decorations do not receive scheduled action triggers.' },
  { name: 'onTrigger', phase: 'Action trigger', budgetMs: 25, signature: 'onTrigger(instance, ctx)', notes: 'Called when play reaches an enabled action instance (in deterministic floor order). ctx = { floor, songPosition, triggerTime, beat, bpm, pitch, isStartReplay }. Never fire one-shot flashes when ctx.isStartReplay is true!' },
  { name: 'onUpdate', phase: 'Per frame', budgetMs: 25, signature: 'onUpdate(ctx)', notes: 'Called every gameplay frame. ctx = { songPosition, dspTime, beat, deltaTime, unscaledDeltaTime, floor, bpm, pitch, paused }.' },
  { name: 'onLateUpdate', phase: 'Per late frame', budgetMs: 25, signature: 'onLateUpdate(ctx)', notes: 'Called after ADOFAI updates camera & transforms. ctx = { songPosition, beat, deltaTime, floor, bpm, pitch, paused }. Ideal for camera.setDelta, overlay.setBox, decoration.projectViewport/setShader.' },
  { name: 'onPause', phase: 'Pause toggle', budgetMs: 25, signature: 'onPause(paused)', notes: 'paused is boolean. Freeze visual progress while paused.' },
  { name: 'onRewind', phase: 'Rewind / restart / exit play', budgetMs: 25, signature: 'onRewind(ctx)', notes: 'Core automatically clears camera delta, overlays, controls, and deco quads first, then invokes onRewind({ floor, isRestart, reason }) where reason is "ExitPlayMode" \\| "Restart" \\| "CheckpointRewind". Clear all script arrays/timers here.' },
  { name: 'onEditorPreview', phase: 'Editor loop', budgetMs: 25, signature: 'onEditorPreview(instances, dt)', notes: 'Runs in a separate editor sandbox while editing (outside play mode). Keep lightweight; avoid mutating gameplay controls or triggering flashes.' },
  { name: 'onDispose', phase: 'Session end', budgetMs: 25, signature: 'onDispose()', notes: 'Final cleanup before Jint engine disposal.' },
] as const

export const SCRIPT_SIGNATURES: readonly string[] = [
  'pev.log(message)',
  'pev.clock()',
  'pev.chart.info()',
  'pev.chart.getTile(floor)',
  'pev.chart.floorToSeconds(floor)',
  'pev.chart.beatsToSeconds(beats, floor)',
  'pev.chart.secondsToBeats(seconds, floor)',
  'pev.chart.resolveTargetFloor(source, relativeTo, offset)',
  'pev.audio.spectrum(bins)',
  'pev.camera.setDelta(dx, dy, rotation, zoom)',
  'pev.camera.clearDelta()',
  'pev.native.trigger(type, floor, props)',
  'pev.native.emitCompile(floor, type, props)',
  'pev.overlay.setBox(key, opts)',
  'pev.overlay.clearBox(key)',
  'pev.decoration.projectViewport(uid)',
  'pev.decoration.setShader(uid, bundlePath, shaderName, uniforms)',
  'pev.decoration.clearShader(uid)',
  'pev.controls.set(key, value, priority)',
  'pev.controls.get(key)',
  'pev.controls.clear()',
] as const

export interface ExampleIndexEntry {
  file: string
  packageId: string
  tier: 'script' | 'native' | 'hybrid'
  events: readonly { id: string; kind: 'action' | 'decoration'; category: string }[]
  demonstrates: string
}

export const EXAMPLE_INDEX: readonly ExampleIndexEntry[] = [
  {
    file: 'CameraWarp.event',
    packageId: 'pev.camera-warp',
    tier: 'script',
    events: [{ id: 'pev.camera-warp', kind: 'action', category: 'VisualFx' }],
    demonstrates: 'Zero-prompt script combining additive camera zoom/rotation delta with native Flash easing and isStartReplay guard.',
  },
  {
    file: 'ScreenShake.event',
    packageId: 'pev.screen-shake',
    tier: 'script',
    events: [{ id: 'pev.screen-shake', kind: 'action', category: 'VisualFx' }],
    demonstrates: 'Zero-prompt script using Tile parameter + resolveTargetFloor + target-tile BPM beatsToSeconds for speed-change-safe camera shake.',
  },
  {
    file: 'Pulse.event',
    packageId: 'pev.pulse',
    tier: 'script',
    events: [{ id: 'pev.pulse', kind: 'action', category: 'VisualFx' }],
    demonstrates: 'Zero-prompt script driving bounded pev.overlay.setBox/clearBox animated envelopes with clean lifecycle recycling.',
  },
  {
    file: 'ColorGrading.event',
    packageId: 'pev.color-grading',
    tier: 'native',
    events: [{ id: 'pev.color-grading', kind: 'action', category: 'VisualFx' }],
    demonstrates: 'Full-screen AfterPost camera pass (ICameraPassHost), .cube LUT + curve baking, IExportAssetProvider, and single-transaction IMGUI IInspectorWidget.',
  },
  {
    file: 'BlackHole.event',
    packageId: 'pev.black-hole',
    tier: 'native',
    events: [{ id: 'pev.black-hole', kind: 'decoration', category: 'DecorationFx' }],
    demonstrates: 'Native decoration carrier with per-depth GrabPass gravitational lensing shader, exact 4-corner unclipped viewport projection, and native MoveDecorations compatibility.',
  },
  {
    file: 'NoiseField.event',
    packageId: 'pev.noise-field',
    tier: 'native',
    events: [
      { id: 'pev.noise-field', kind: 'decoration', category: 'DecorationFx' },
      { id: 'pev.noise-field-state', kind: 'action', category: 'DecorationFx' },
    ],
    demonstrates: 'Multi-event package (decoration + state-changer action), ComputeShader pipeline, planet contact ripples (IPlanetQuery), 9-direction Choice anchor, SortingGroup layering, and 100%=1x1 tile native sprite/gizmo sync.',
  },
  {
    file: 'Video.event',
    packageId: 'pev.video',
    tier: 'native',
    events: [{ id: 'pev.video', kind: 'decoration', category: 'DecorationFx' }],
    demonstrates: 'Native decoration hosting external chart-relative File(Video), FFmpeg frame decoding, IAudioHost managed audio channel sync, pivotOffset inheritance, and automatic export.',
  },
] as const

export interface IntentDecisionRow {
  intent: string
  tier: 'script' | 'native' | 'hybrid'
  kind: 'action' | 'decoration' | 'multi-event'
  recommendedApis: string
  reference: string
  rationale: string
}

export const INTENT_MATRIX: readonly IntentDecisionRow[] = [
  {
    intent: 'Camera shake, zoom punch, sway, beat-synced camera motion',
    tier: 'script',
    kind: 'action',
    recommendedApis: 'pev.camera.setDelta / clearDelta, pev.chart.beatsToSeconds, pev.chart.resolveTargetFloor',
    reference: 'ScreenShake.event / CameraWarp.event / template: "shake"',
    rationale: 'Zero-prompt sandboxed JS; additive camera arbitration coexists cleanly with other packages and native MoveCamera.',
  },
  {
    intent: 'Simple HUD bars, flash bands, vignette rectangles, audio-reactive spectrum bars',
    tier: 'script',
    kind: 'action',
    recommendedApis: 'pev.overlay.setBox / clearBox (<=64 boxes), pev.audio.spectrum(64..512), pev.native.trigger("Flash")',
    reference: 'Pulse.event / template: "pulse" or "spectrum"',
    rationale: 'Zero-prompt sandboxed JS; supports Visual Graph editing in PEV Studio when using only graph nodes.',
  },
  {
    intent: 'Gameplay rule tweaks (zoom override, judge window scale, no-fail, input lock, HUD hide, hitsound/music mute)',
    tier: 'script',
    kind: 'action',
    recommendedApis: 'pev.controls.set(key, value, priority) / get / clear',
    reference: 'template: "showcase" (script/main.js)',
    rationale: 'All 10 ControlKeys are exposed to both script and native tiers and automatically roll back on rewind/dispose.',
  },
  {
    intent: 'Compile-time native Flash / Bloom / SetConditionalEvents orchestration',
    tier: 'script',
    kind: 'action',
    recommendedApis: 'onCompile + pev.native.emitCompile(floor, "Flash" \\| "Bloom" \\| "SetConditionalEvents", props)',
    reference: 'template: "showcase" (script/main.js)',
    rationale: 'Injects validated native ADOFAI events into the runtime timeline without mutating the saved .adofai file.',
  },
  {
    intent: 'Custom shader attached to an existing decoration (without custom C# render passes)',
    tier: 'script',
    kind: 'decoration',
    recommendedApis: 'pev.decoration.setShader(uid, bundlePath, shaderName, uniforms) + AssetBundle in package',
    reference: 'template: "showcase" (script/main.js)',
    rationale: 'Zero-prompt JS can bind Unity AssetBundle shaders and numeric/color/vector uniforms directly onto decoration quads.',
  },
  {
    intent: 'Full-screen post-processing (color grading, LUT, blur, chromatic aberration, CRT, glitch, custom render passes)',
    tier: 'native',
    kind: 'action',
    recommendedApis: 'ICameraPassHost.RegisterPass (BeforePost/AfterPost/Overlay) + AssetBundle shader + optional IExportAssetProvider',
    reference: 'ColorGrading.event',
    rationale: 'Full-screen RenderTexture blits require C# Graphics.Blit via ICameraPassHost.',
  },
  {
    intent: 'Draggable/scalable world-space visual object inheriting MoveDecorations (lensing, noise field, video plane, custom mesh/particles)',
    tier: 'native',
    kind: 'decoration',
    recommendedApis: 'IDecorationVisualHost.TryGetVisual(uid), NativeRenderer.transform, 100%=1x1 tile transparent carrier sprite sync',
    reference: 'NoiseField.event / BlackHole.event / Video.event',
    rationale: 'Native AddDecoration carrier gives native gizmos, MoveDecorations, copy/paste, multi-select, depth, and undo for free.',
  },
  {
    intent: 'Planet-reactive mechanics, custom judgment scoring/override, real-time hit/miss/beat signals, custom audio stems or song ducking',
    tier: 'native',
    kind: 'action',
    recommendedApis: 'IGameSignals.Subscribe(ownerId, ...), IJudgmentInterceptor.Register(ownerId, ...), IPlanetQuery, IAudioHost.CreateChannel / RequestSongDuck',
    reference: 'template: "showcase" (native/Showcase.cs)',
    rationale: 'Direct gameplay telemetry, judgment interception, planet positions, and DSP-synced audio channels live on native PEV.Contracts.',
  },
  {
    intent: 'Custom editor inspector tool (color wheel, curve editor, multi-instance generator) with Undo/Redo',
    tier: 'native',
    kind: 'action',
    recommendedApis: 'IInspectorWidget (MountUnityUi / OnDrawOverlayGui) + IEditorHost.BeginTransaction + IParamMutation.TrySet',
    reference: 'ColorGrading.event / template: "showcase"',
    rationale: 'Custom inspector UIs require C#; prefer native Choice/Float/Color/Bool params whenever possible to match ADOFAI visual style.',
  },
  {
    intent: 'Paired world object + timeline state controller (e.g. spawn area + trigger state/phase transitions by tag)',
    tier: 'native',
    kind: 'multi-event',
    recommendedApis: 'manifest.events[] containing one kind:"decoration" + one kind:"action" targeting tag',
    reference: 'NoiseField.event (pev.noise-field + pev.noise-field-state)',
    rationale: 'Single self-contained .event package shares one module/runtime while preserving clean native decoration + action separation.',
  },
] as const

const OVERVIEW_MD = `# PEV ${CORE_VERSION} LTS + PEV Studio — Architecture & Intent Alignment Guide

PEV.Core \`${CORE_VERSION}\` (Contract ABI v${CONTRACT_VERSION}, Manifest Schema ${MANIFEST_SCHEMA}) is the released **v${CORE_VERSION} LTS feature-agnostic micro-core** for *A Dance of Fire and Ice* (ADOFAI), released 2027-01-02. See docs/TRANSLATOR-CONTRACT.md and docs/SUPPORTED.md. All custom event logic, parameters, icons, shaders, and UI live strictly inside self-contained \`.event\` ZIP packages.

## 1. The 6 Iron Rules (Non-Negotiable for Every \`.event\`)

1. **Choose the lightest tier that satisfies the user's intent**:
   - Prefer \`tier: "script"\` (Jint JS sandbox) whenever possible — it runs **immediately with zero trust prompt** for any player opening a chart.
   - Use \`tier: "native"\` or \`tier: "hybrid"\` (C# \`.NET Framework 4.8\` DLL) only when the effect truly requires \`ICameraPassHost\`, ComputeShaders, custom meshes/RenderTextures, \`IGameSignals\`, \`IJudgmentInterceptor\`, \`IAudioHost\` channels/ducking, \`IPlanetQuery\`, \`IInspectorWidget\`, \`IExportAssetProvider\`, or \`IPackageMigrator\`.
2. **Respect native ADOFAI carriers**:
   - \`kind: "action"\` lives on a tile (persisted via lossless \`EditorComment\` carrier whose comment begins with the contract prefix \`@PEV2 \` followed by JSON).
   - \`kind: "decoration"\` is a native object row (\`AddDecoration\` by default; optional \`decoration.nativeType\` can select \`AddParticle\`, \`AddText\`, or \`AddObject\`). All payload is in a trailing space-separated \`pev3:<base64url>\` token in the native \`tag\`; \`decorationImage\` and \`maskingTarget\` are no longer forcibly hidden by the PEV host (empty unless the player or the event uses an image); three official manifests deliberately use \`hideNative\` for native semantics their custom renderers do not implement (NoiseField blendMode; BlackHole blendMode/maskingType/maskingTarget; Video maskingType/maskingTarget/syncFloorDepth). These are explicit v3.0.0 LTS specification boundaries — do not claim all native fields are returned, and disclose any hidden fields. PEV strips the token from the inspector, decoration list, native tags, \`gameObject.name\`, and \`IParamSnapshot.Tag\`; the event receives only the user's tag.
   - **The user tag is free-form except for the reserved carrier suffix**: multiple words are allowed, but a trailing space-separated token starting with \`pev3:\` is reserved for PEV storage. Do not end player tags with \`pev3:...\`; such tokens are treated as carriers (and malformed ones become read-only placeholders). \`decoration.defaultTag\` MUST be \`""\` (or omitted) because the runtime appends its own token after it. Legacy \`pev2:\` + \`pev/<id>\` charts are read-only compatible and migrate to \`pev3:\` on save.
3. **Prefer native inspector controls over custom UI**:
   - Use native \`Choice\`, \`Float\`, \`Int\`, \`Bool\`, \`Color\`, \`Tile\`, \`Vector2\`, \`FloatPair\`, \`Enum:Ease\`, \`File\`, \`Note\` parameters so the inspector looks 100% native to ADOFAI.
   - For \`kind: "decoration"\`, follow the **\`scale = [100, 100]\` = 1×1 ADOFAI tile (\`tileSize × tileSize\`, 1.5×1.5 world units on standard Long tiles)** convention and sync a transparent carrier sprite if you draw custom geometry.
4. **Strict single-package self-containment**:
   - A \`.event\` package reads only from its own ZIP archive (\`IVirtualAssets\`) or explicitly declared chart-relative files (\`File\` param / \`IExportAssetProvider\`). Never depend on another \`.event\` package.
5. **Time-reversibility & clean resource ownership**:
   - Every visual, audio, camera, control, signal, and judgment effect MUST cleanly reset in \`onRewind\`/\`OnRewind\` and \`onDispose\`/\`Dispose\`.
   - Never fire one-shot bursts (like \`pev.native.trigger("Flash", ...)\`) when \`ctx.isStartReplay\` is \`true\`.
   - Native modules MUST pass \`session.ResourceOwnerId\` (or \`editor.ResourceOwnerId\`) — never raw \`package.PackageId\` — when registering passes, audio, signals, judgments, overlays, or controls.
6. **Never assume core changes**:
   - Never assume changes to \`PEV.Core\` or \`PEV.Contracts\`. Always gate optional host features with \`core.HasCapability(...)\` and put editor-only capabilities (\`editor.*\`, \`export.*\`) in \`capabilities.optional\`, NOT \`capabilities.required\`.

## 2. Intent-to-Architecture Decision Matrix

| User Intent | Tier | Kind | Primary APIs | Reference |
|---|---|---|---|---|
${INTENT_MATRIX.map(r => `| ${r.intent} | \`${r.tier}\` | \`${r.kind}\` | ${r.recommendedApis} | ${r.reference} |`).join('\n')}

## 3. Official Sealed Example Packages (\`import_package\` References)

| Example Archive | Tier | Events | What It Demonstrates |
|---|---|---|---|
${EXAMPLE_INDEX.map(e => `| \`${e.file}\` | \`${e.tier}\` | ${e.events.map(x => `\`${x.id}\` (${x.kind})`).join(', ')} | ${e.demonstrates} |`).join('\n')}

## 4. All 14 Core Capabilities (v3.0.0 LTS baseline) (\`PEV.Core ${CORE_VERSION}\`)

| Capability ID | Script \`required\`? | Editor Only? | Meaning |
|---|---|---|---|
${CAPABILITIES.map(c => `| \`${c.id}\` | ${c.scriptAllowed ? 'Yes' : 'No'} | ${c.editorOnly ? 'Yes (put in \`optional\`!)' : 'No'} | ${c.summary} |`).join('\n')}

## 5. AI-to-User Intent Alignment Protocol

Before authoring code for an ambiguous user request, confirm these 4 high-impact decisions (or state your sensible defaults clearly):
1. **Carrier kind**: Timeline trigger on a tile (\`action\`) vs draggable/MoveDecorations-driven world object (\`decoration\`) vs paired decoration + state action?
2. **Tier & trust UX**: Can this be done with zero-prompt \`script\` (recommended default), or does it genuinely need \`native\` C# (one-time SHA-256 trust prompt)?
3. **Timing model**: Duration in **beats** (adapts to BPM changes via \`beatsToSeconds\`) or **seconds**? Should \`angleOffset\` or a \`Tile\` tempo reference be exposed?
4. **Behavior on rewind/pause & editor preview**: Should it preview live in the editor? How should overlapping triggers combine (replace, stack, or independent)?

## 6. v3.0.0 LTS Security, Trust & Resource Boundaries

- **Studio/MCP never execute package JavaScript.** There is no \`simulate_script\` tool, no Node \`vm\` script-simulation tool, and no opt-in switch or environment variable (the historical \`PEV_STUDIO_ALLOW_UNSAFE_SIMULATION\` enables nothing). \`validate\` is static analysis and \`simulate_graph\` is a numeric graph preview; runtime script behavior and real Jint timing require an in-game playtest.
- **Trust is narrow.** TrustGate is first-use SHA-256 TOFU over the \`runtime/**/*.dll\` byte set only; it does not cover scripts, assets, manifest entry declarations, authors or the whole package. The same DLL-set digest shares one approval. Revocation takes full effect on the next load/restart; already-loaded assemblies cannot be unloaded while the game runs, so revocation is not an immediate kill switch. Once trusted, native code runs in-process with the user's privileges.
- **Resource caps (official modules and script sandbox):** scripts — 256 MiB aggregate memory (32 MiB/engine, at most 8 concurrently admitted engines) and 2000 ms aggregate CPU per rolling 5000 ms window; ColorGrading — 16 MiB per LUT file, cache 8 entries/12 MiB estimated, 8 active layers per module; Video — FFmpeg global concurrency 2, queue 16, 60 s wait, cache 64 entries/256 MiB, RT ≤ 8,294,400 pixels per surface, global 8 RTs/128 MiB estimated, 16 surfaces per session, only \`ffmpeg\` resolved from trusted absolute entries of the system PATH; NoiseField — 12 layers globally and 256 MiB estimated render-texture budget. These are bounded best-effort budgets, not an OS sandbox for trusted third-party native code.
- **Known native-field boundary.** The host no longer force-hides \`decorationImage\`/\`maskingTarget\` on ordinary carriers, but BlackHole (\`blendMode/maskingType/maskingTarget\`), Video (\`maskingType/maskingTarget/syncFloorDepth\`) and NoiseField (\`blendMode\`) use \`hideNative\` for native semantics their custom renderers do not implement. Do not claim every native field is returned.
- **Compatibility scope.** LTS covers Contract 1 events plus old 2.0/2.1 packages and charts. \`v3.0.0-rc.1\` is a historical pre-release and is not supported; old rc.1 charts containing official event rows must remove and re-add those events or migrate them. Core/Host internals are not frozen; future ADOFAI/Unity adaptation is handled in Host/Core without changing the developer language. No fixed calendar SLA/EOL is promised.
`

const MANIFEST_MD = `# PEV Schema 2 — \`manifest.json\` Complete Specification

Every \`.event\` ZIP archive MUST contain a UTF-8 \`manifest.json\` at the archive root with \`"schema": 2\`, no duplicate JSON keys, and no \`NaN\`/\`Infinity\`.

## 1. Package-Level Fields

\`\`\`json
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
\`\`\`

- **Single-event shorthand**: If \`events\` is omitted/empty, the root object itself acts as the single event (must provide \`id\`, \`kind\`, \`category\`, \`params\`, etc.). Prefer explicit \`events: [...]\` for clarity and Studio compatibility.
- **\`packageId\`**: 1+ chars, cannot be \`.\`, \`..\`, contain \`..\`, whitespace, control chars, or \`/ \\ : * ? " < > |\`.
- **\`runtime.tier\`**:
  - \`"script"\`: requires \`runtime.script\` (<= 4 MiB). Zero trust prompt.
  - \`"native"\`: requires \`runtime.assembly\` (must be \`runtime/<Name>.dll\`, <= 64 MiB) and \`runtime.entryType\` (full CLR type name implementing \`IPevEventModule\`).
  - \`"hybrid"\`: requires \`runtime.script\`, \`runtime.assembly\`, AND \`runtime.entryType\`. Declare \`"runtime.hybrid"\` in \`capabilities.required\`.
- **\`legacyContentSha256V1\` / \`legacyAssemblySha256V1\`**: optional package-level arrays of unique 64-hex fingerprints used only so old chart/package locks can still select this provider during migration. \`legacyContentSha256V1\` lists previous package content hashes; \`legacyAssemblySha256V1\` lists pre-content-hash native DLL-set hashes from v2.0.0 locks. They do not relax trust approval for new native binaries and do not change the event data version. Never invent old hashes; only list fingerprints of your own previously published packages.
- **\`capabilities\`**:
  - \`required\` and \`optional\` arrays of unique capability IDs (case-insensitive, <= 128 total, each 1..128 chars).
  - **CRITICAL**: For \`tier: "script"\`, \`capabilities.required\` may ONLY contain \`storage.*\` or \`runtime.stable-floor-order\`.
  - **CRITICAL**: Never put \`editor.*\` or \`export.*\` in \`capabilities.required\` if the package must activate during gameplay! Put them in \`capabilities.optional\` and check \`core.HasCapability(...)\` at runtime.
- **\`settings\`**: Global per-package toggles rendered in UMM settings panel. **Only \`type: "Bool"\` is editable/supported** (read in native C# via \`package.Settings.GetBool(name, fallback)\`; scripts cannot read package settings).

## 2. Event Entry Fields

| Field | Type | Rules & Defaults |
|---|---|---|
| \`id\` | string | Required. Globally unique, not \`"pev.missing"\`, no whitespace, control chars, \`/\`, \`\\\`, \`:\`. |
| \`kind\` | \`"action"\` \\| \`"decoration"\` | Default \`"action"\`. |
| \`category\` | string | One of: ${CATEGORIES.map(c => `\`${c}\``).join(', ')}. (\`"Favorites"\` is rejected and falls back to \`VisualFx\`.) |
| \`name\` | string \\| locale map | Localized button/title text. Keys normalized: \`en\`/\`English\`, \`zh-CN\`/\`zh\`/\`ChineseSimplified\`, \`zh-TW\`/\`ChineseTraditional\`, \`ja\`/\`Japanese\`, \`ko\`/\`Korean\`. |
| \`icon\` | string | Optional package-relative PNG/image path (<= 8 MiB). Inherits package \`icon\` if omitted. |
| \`preferredSlot\` | int >= 1 | Optional 1-based slot hint within category (vanilla buttons take priority; collisions shift cleanly). |
| \`allowFirstFloor\` | bool | Default \`true\`. Set \`false\` to disallow placement on floor 0. |
| \`script\` | string | Optional per-event JS entry override for \`script\`/\`hybrid\` tiers (package \`runtime.script\` must still exist as default). |
| \`groups\` | array | Optional inspector tabs for \`kind:"action"\`: \`[{ "name": "Basic", "icon": "Misc", "default": true, "label": { "en": "Basic", "zh-CN": "基础" } }]\`. **Note**: Do NOT put custom \`groups\` on \`kind:"decoration"\` (ADOFAI AddDecoration uses its own native groups; unknown group names fall back to default group). |
| \`decoration\` | object | For \`kind:"decoration"\` only: \`nativeType\` (optional; \`AddDecoration\` default, or \`AddParticle\`/\`AddText\`/\`AddObject\`), \`defaultColor\` (6/8 hex), \`defaultTag\` (**MUST be \`""\` or omitted**), \`listName\` (locale map), \`hideNative\` (string array of native fields to hide; only hide what is genuinely not implemented). |
| \`params\` | array | Ordered parameter specs (sorted by \`order\`, 32-bit int). |

## 3. All 14 Parameter Types

| Type | Default JSON Shape | Notes |
|---|---|---|
${PARAM_TYPES.map(p => `| \`${p.type}\` | ${p.defaultFormat} | ${p.notes} |`).join('\n')}

Only the types in this table plus \`Enum:<Name>\` are manifest parameter types. The runtime rejects other names (including internal ADOFAI \`PropertyType\` names such as \`MinMaxGradient\`, \`Vector2Range\` or \`Export\`) when parsing the manifest. \`LongString\` is translated to ADOFAI's real \`"Text"\` PropertyInfo dictionary key automatically; the legacy alias \`"Text"\` is still accepted in old manifests. \`File\` always supplies a host \`fileType\` (default \`"Audio"\` when \`fileKind\` is omitted).

**Static \`Enum:\` validation and the local host enum catalog:** no host enum catalog is committed to this repository or shipped in Studio ZIPs, bundles or event packages. Studio \`validate\`, the MCP server and \`tools/pack_event.py\` verify \`Enum:<Name>\` types/members/defaults only against an explicitly configured local catalog generated with \`tools/HostEnumCatalog\` (source bundled with zero game data inside \`PEV.Studio/tools/HostEnumCatalog/\` so Studio users do not need to clone the repository) from the user's own legal ADOFAI r152 installation. Write it outside the repository (e.g. \`$env:LOCALAPPDATA/PEV/host-enums-r152.json\`) and pass it via \`PEV_HOST_ENUMS_PATH\` (Studio/MCP process environment) or \`--host-enums\` (\`pack_event.py\`; \`node build.mjs --host-enums\` for a Studio build self-check). Without a catalog, \`Enum:\` parameters fail closed as unverifiable while non-Enum parameters still validate. Reference r152 counts: 182 Managed DLLs scanned, 110 assemblies with enums, 3419 enums, 32953 members. Static metadata is a superset of the assemblies loaded at runtime and is not runtime-reflection equivalent; see KNOWN-ISSUES. Historical public copies of the formerly committed host enum catalog are a disclosed redistribution risk, not a current deliverable. Public CI uses a synthetic, non-game-derived fixture.

## 4. Parameter Rules, Visibility & Reserved Names

- **Host-bound parameter names**:
  - \`tag\` MUST have \`type: "String"\`.
  - \`angleOffset\` on \`kind: "action"\` MUST have \`type: "Float"\` (180° = 1 beat; negative values trigger earlier on timeline!).
- **Reserved names (NEVER declare as params)**:
  - All events: ${RESERVED_PARAMS.map(r => `\`${r}\``).join(', ')}, and anything starting with \`__pev\`.
  - Decorations additionally reserve: \`decorationImage\`, \`maskingTarget\`.
- **Native visibility boundary (disclosed):** the PEV host no longer force-hides \`decorationImage\`/\`maskingTarget\` on ordinary carriers. Official BlackHole (\`blendMode/maskingType/maskingTarget\`), Video (\`maskingType/maskingTarget/syncFloorDepth\`) and NoiseField (\`blendMode\`) use \`hideNative\` because their custom renderers do not implement those native semantics. Never claim all native fields are returned; disclose any \`hideNative\` fields in your own event.
- **Decoration native passthrough properties** (already exist on native \`AddDecoration\`; can be referenced in \`showIf\`/\`hideIf\` without redeclaring):
  - ${DECORATION_PASSTHROUGH_PARAMS.map(r => `\`${r}\``).join(', ')}.
- **Native passthrough type safety**: a declared parameter reuses the bare native field only when its manifest type is strictly compatible with that family's real \`PropertyInfo.type\` (and, for \`Enum:<Name>\`, with the host \`enumType\`). \`String\`/\`LongString\` may feed native \`Color\` for legacy hex colors; a string never feeds \`AddParticle.color\` (\`MinMaxGradient\`). \`Choice\` never reuses a native enum. An incompatible declaration is published under a generated \`__pev_...\` key instead and does not drive or overwrite the native field. Do not declare \`MinMaxGradient\`.
- **Visibility conditions (\`showIf\` / \`hideIf\`)**:
  - Must be flat arrays of \`[paramName, compareValue, ...]\` pairs (even length).
  - Each reference must name a declared parameter in the same event; decoration manifests may also reference undeclared native passthrough fields listed above. Unknown references are rejected.
  - Undeclared native references must exist on the selected \`decoration.nativeType\` family: AddDecoration owns all listed native fields; AddText omits tile/hitbox/failHitbox*; AddParticle omits opacity/tile/hitbox/failHitbox*; AddObject omits color/opacity/tile/hitbox/failHitbox*. A reference to a field missing from that family would make host \`propertiesInfo[key]\` throw.
  - Comparison values must be scalar strings/booleans/finite numbers. For \`Int\`/\`Rating\` targets the text must parse as an Int32 integer; for \`Float\` it must be a finite number string; for \`Bool\` it must be exactly \`"true"\`, \`"false"\` or \`"Enabled"\` after boolean normalization. Other targets compare text without numeric conversion.
  - PEV enforces **strict AND** semantics across all pairs on decorations (fixing ADOFAI's built-in OR quirk).
  - Forward references to parameters declared later in \`params\` are allowed.
- **Numeric defaults and bounds**:
  - All defaults are validated before host construction: \`Float\` single-range finite number; \`Int\` exact Int32 JSON integer; \`Rating\` finite number that host \`Convert.ToInt32\` can round into Int32; \`Bool\` boolean; string types strings; \`Vector2\`/\`FloatPair\` two finite single-range numbers (FloatPair default required); \`Tile\` exact Int32 plus case-sensitive direction; \`Note\` unrestricted.
  - \`min\`/\`max\` are accepted only for \`Int\`/\`Rating\`/\`Tile\` (exact Int32) and \`Float\`/\`FloatPair\` (finite Single range), with \`min <= max\`. Bounds on any other type (including \`Choice\`, \`Bool\`, \`String\`, \`Vector2\`, enums) are rejected.
  - \`order\` must be an Int32 integer (or omitted/null); \`hidden\` must be a boolean.

## 5. Archive & Path Security Limits

- Max entries: \`${SANDBOX_LIMITS.maxPackageEntries}\` | Max expanded & compressed size: \`${SANDBOX_LIMITS.maxPackageMiB} MiB\` | Max ZIP directory: \`2 MiB\`
- Per-file limits: \`manifest.json\` <= \`${SANDBOX_LIMITS.maxManifestMiB} MiB\`, scripts <= \`${SANDBOX_LIMITS.maxScriptMiB} MiB\`, icons <= \`${SANDBOX_LIMITS.maxIconMiB} MiB\`, assemblies/files <= \`${SANDBOX_LIMITS.maxAssemblyMiB} MiB\`, max \`runtime/*.dll\` count = \`${SANDBOX_LIMITS.maxRuntimeDlls}\` (unique basenames, case-insensitive).
- All package paths must use canonical \`/\` separators, no leading \`/\`, no \`..\`, no control chars or Windows reserved device names (\`CON\`, \`PRN\`, \`AUX\`, \`NUL\`, \`COM0-9\`, \`LPT0-9\`), no symlinks/reparse points.
- \`tools/pack_event.py\` preserves arbitrary package resource layouts (\`shaders/\`, \`locales/\`, \`data/\`, \`Assets/\`, extensionless \`LICENSE\`/\`NOTICE\`, files such as \`dialog.log.json\`, etc.). It rejects symlinks/reparse points and hard links (\`st_nlink > 1\` on collected files; excluded names are skipped first), and excludes development artifacts (\`.cs\`, \`.csproj\`, \`.pdb\`, \`.user\`), case-insensitive VCS/editor/build output directories (\`bin\`/\`obj\`/\`.vs\`/\`__pycache__\`), hidden/system-attributed entries, dot-files/directories, and known secret/log/editor/package-cache names/suffixes: \`.log\`, \`.log.<digits>[.gz]\`, \`.log.old/gz/bz2/xz/zip/txt\`, \`.log.YYYY-MM-DD[.gz]\`, \`.key\`, \`.pem\` (including \`.pem.*\`), \`.key.*\`, \`.pfx\`, \`.p12\`, \`.env\`/\`.env.*\`, \`.tmp\`, \`.bak\`, \`.swp\`, \`.swo\`, \`.ppk\`, \`.kdbx\`, \`.jks\`, \`.gpg\`, \`.ovpn\`, \`.ulf\`, \`.adofai\`, \`.adozip\`, \`.event\`, \`.zip\`; and non-image names/prefixes \`id_rsa\`/\`id_dsa\`/\`id_ecdsa\`/\`id_ed25519\` (including \`_sk\` variants), \`private_key\`/\`private-key\`, \`client_secret\`, \`service_account\`/\`service-account\`, \`credentials\`, \`token_\`/\`token.\`, \`unity_lic*\`, plus exact names \`secrets.json\`, \`credentials.json\`, \`token.json\`, \`server.p8\`, \`server.keystore\`, \`backup.kdb\`, \`private-key.txt\`, \`id_rsa.txt\`. This is credential hygiene, not content DLP: authors remain responsible for not placing secrets in normal asset files or distributing hardlinked/copied data.
`

const SCRIPT_API_MD = `# PEV ${CORE_VERSION} Light Tier — JavaScript Sandbox API (\`pev.*\`)

Light-tier scripts (\`tier: "script"\` or the JS half of \`tier: "hybrid"\`) run in the **Jint ES engine**. Script-only packages need no approval. Hybrid packages require Core approval of the native fingerprint before activation. Each phase (compile, playback, editor preview) gets its own **isolated sandbox instance** and unique \`ResourceOwnerId\`.

## 1. Exact Sandbox Budgets & Fault Isolation

| Limit | Value | Consequence if Exceeded |
|---|---|---|
| Memory | \`${SANDBOX_LIMITS.maxMemoryBytes / (1024 * 1024)} MiB\` | Sandbox trips, rolls back all owned visuals/controls, isolated from chart |
| Statements per call | \`${SANDBOX_LIMITS.maxStatementsPerCall.toLocaleString('en-US')}\` | Fault & isolate |
| Cold start / warmup budget | \`${SANDBOX_LIMITS.coldStartBudgetMs} ms\` | Fault & isolate |
| \`onCompile\` / \`onStart\` budget | \`${SANDBOX_LIMITS.lifecycleBudgetMs} ms\` | Fault & isolate |
| Per-frame / trigger / rewind budget | \`${SANDBOX_LIMITS.frameBudgetMs} ms\` | Fault & isolate |
| Regex timeout / recursion depth | \`${SANDBOX_LIMITS.regexTimeoutMs} ms\` / \`${SANDBOX_LIMITS.recursionLimit}\` | Fault & isolate |
| JSON payload max size / depth | \`1 MiB\` / \`${SANDBOX_LIMITS.maxJsonDepth}\` | Call ignored / returns \`false\` |
| Max overlay boxes / deco quads | \`${SANDBOX_LIMITS.maxOverlayBoxes}\` / \`${SANDBOX_LIMITS.maxDecoQuads}\` | Extra creations ignored |
| Max compile emits / control keys / shaders | \`${SANDBOX_LIMITS.maxCompileEmits}\` / \`${SANDBOX_LIMITS.maxControlKeys}\` / \`${SANDBOX_LIMITS.maxShaderKeys}\` | Rejected / ignored |
| Process-wide aggregate script memory | \`256 MiB\` (32 MiB per engine; at most **8** concurrently admitted engines) | Admission fails; the excess engine faults on init while existing engines keep running |
| Process-wide aggregate script CPU | \`2000 ms\` per rolling \`5000 ms\` window across all live engines | When the window total exceeds the budget, a caller whose own samples exceed its fair share (\`2000 ms / live engines\`) is isolated; light peers keep running |
| Max simultaneous live engines | Quota \`${SANDBOX_LIMITS.maxLiveEngines}\`, but at most **8** can be admitted concurrently by the 256 MiB aggregate memory budget | Additional engines fault on init |

The first successful callback gets at least \`${SANDBOX_LIMITS.warmupCallBudgetMs} ms\`. Later calls use the normal budgets above. **On Windows these time budgets are measured as current-thread CPU time (kernel+user), so OS scheduler preemption under heavy load does not count against a legitimate script; CPU-heavy loops that stay under the statement limit are isolated by the CPU budget, while tight empty loops are normally isolated first by the 200,000 statements-per-call limit. The CPU-time reading has OS tick granularity and is also checked when a call returns for single long statements; \`Atomics\`/\`SharedArrayBuffer\` are unavailable in the sandbox. Non-Windows hosts fall back to monotonic wall-clock time.** First use of Jint/Unity interop can exceed the frame budget even for short scripts. Studio overlay graphs initialize and immediately clear a zero-size transparent box in \`onStart\`. Check the Core log during a cold game launch. A clean validation report or numeric simulation cannot demonstrate runtime timing.

Process-wide accounting: every script engine reserves its 32 MiB against the 256 MiB aggregate memory budget, so at most 8 engines run concurrently even though the raw engine quota is 32; a 9th engine fails admission on init. CPU samples are summed across all live engines in a rolling 5000 ms window; when the aggregate 2000 ms budget is exceeded, a caller whose own sample total exceeds its fair share is isolated while light peers keep running. Disposing or tripping an engine drops its reservation and samples so remaining packages recover.

Studio/MCP never executes package JavaScript. There is no \`simulate_script\` tool, no Node \`vm\` script-simulation tool, and no opt-in switch or environment variable; \`validate\` is static and \`simulate_graph\` is a numeric graph preview only. Runtime script behavior and real Jint timing must be verified by an in-game playtest.

## 2. Lifecycle Callbacks (Declare as Top-Level JS Functions)

Every \`instance\` object passed to JS has the exact plain shape:
\`\`\`js
{
  uid: "hex-string",      // Globally unique EventUid
  id: "pkg.event-id",     // Manifest event ID
  kind: "action",         // "action" | "decoration"
  floor: 12,              // Tile index (int or null)
  enabled: true,          // Whether event is active
  tag: "",                // Native tag string
  params: { /* raw + effective parameter map */ }
}
\`\`\`

| Callback | Budget | Exact Arguments & Semantics |
|---|---|---|
${SCRIPT_CALLBACKS.map(c => `| \`${c.signature}\` | ${c.budgetMs} ms | ${c.notes} |`).join('\n')}

## 3. Complete \`pev.*\` Host API Dictionary

### Logging & Clock
- \`pev.log(message)\` — Writes to PEV log (max 4096 chars per call, 1 MiB total per sandbox).
- \`pev.clock()\` → \`{ songPosition, visualPosition, dspTime, beat, bpm, pitch, started, paused }\`
  - \`songPosition\` is input-calibrated conductor time (\`minusi\`, shared with audio & triggers).
  - \`visualPosition\` is visual-calibrated time (\`minusv\`).

### Chart Queries (\`pev.chart.*\`)
- \`pev.chart.info()\` → \`{ tileCount, baseBpm, songOffsetMs }\`
- \`pev.chart.getTile(floor)\` → \`{ floor, x, y, bpm, time, midspin, reversed }\` or \`null\`
- \`pev.chart.floorToSeconds(floor)\` → \`number\` (tile entry time in seconds)
- \`pev.chart.beatsToSeconds(beats, referenceFloor)\` → \`number\` (uses BPM at \`referenceFloor\`, falling back to \`baseBpm\`)
- \`pev.chart.secondsToBeats(seconds, referenceFloor)\` → \`number\`
- \`pev.chart.resolveTargetFloor(sourceFloor, relativeTo, offset)\` → clamped \`int\` (\`relativeTo\`: \`"ThisTile"\` | \`"Start"\` | \`"End"\`)

### Audio Spectrum (\`pev.audio.*\`)
- \`pev.audio.spectrum(bins)\` → \`number[]\` of FFT magnitudes. \`bins\` snaps to \`64\`, \`128\`, \`256\`, or \`512\`.

### Additive Camera Arbitration (\`pev.camera.*\`, Writable playback/preview only)
- \`pev.camera.setDelta(dx, dy, rotationDeg, zoomMul)\` — Additive world offset \`(dx, dy)\`, rotation in degrees, multiplicative zoom (\`0.05 < zoomMul < 20\`, else \`1\`). Composes cleanly across packages and native \`MoveCamera\`.
- \`pev.camera.clearDelta()\` — Releases this sandbox's camera channel immediately.

### Screen-Space Overlay Boxes (\`pev.overlay.*\`, max ${SANDBOX_LIMITS.maxOverlayBoxes} keys, Writable only)
- \`pev.overlay.setBox(key, opts)\` — Draws a solid colored UI rectangle in normalized viewport coordinates \`[0, 1]\` (origin bottom-left):
  - \`opts = { x: 0.5, y: 0.5, width: 1, height: 1, alpha: 1, color: "#FFFFFF" }\`
  - Box is hidden automatically when \`alpha <= 0.0005\` or \`width <= 0\` or \`height <= 0\`.
- \`pev.overlay.clearBox(key)\` — Destroys and removes box \`key\`. Always reuse a bounded key pool!

### Decoration Viewport & Custom Shaders (\`pev.decoration.*\`, max ${SANDBOX_LIMITS.maxDecoQuads} quads)
- \`pev.decoration.projectViewport(uid)\` → \`{ x, y, width, height, centerX, centerY }\` in normalized \`[0, 1]\` viewport coords, or \`null\` if invisible/offscreen.
- \`pev.decoration.setShader(uid, bundlePath, shaderName, uniforms)\` — Loads \`shaderName\` from package-embedded Unity AssetBundle \`bundlePath\` (max ${SANDBOX_LIMITS.maxShaderKeys} cached shaders per package), attaches a sorting-matched quad onto the decoration, and binds \`uniforms\` (numbers → \`SetFloat\`, hex strings → \`SetColor\`, 2..4 number arrays → \`SetVector\`).
- \`pev.decoration.clearShader(uid)\` — Destroys the shader quad & material for \`uid\`.

### Priority Control Arbitrator (\`pev.controls.*\`, max ${SANDBOX_LIMITS.maxControlKeys} keys, Writable only)
- \`pev.controls.set(key, value, priority)\` → \`boolean\`. Updates in-place per \`(sandbox, key)\` so per-frame updates stay O(1). Higher integer \`priority\` wins (latest wins ties). Auto-rolled back on \`onRewind\`/\`onDispose\`.
- \`pev.controls.get(key)\` → current effective arbitrated value across all packages, or \`null\`.
- \`pev.controls.clear()\` — Clears all controls owned by this sandbox.

**All 10 Native Enforced Control Keys:**

| Key | Type | Valid Range | Runtime Effect |
|---|---|---|---|
${CONTROL_KEYS.map(k => `| \`${k.key}\` | \`${k.type}\` | ${k.range ?? 'bool'} | ${k.summary} |`).join('\n')}

*(Custom package-defined keys are also stored opaquely for inter-event coordination inside a package.)*

### Whitelisted Native ADOFAI Events (\`pev.native.*\`)
- \`pev.native.emitCompile(floor, eventType, props)\` → \`boolean\` (**ONLY inside \`onCompile\`**, max ${SANDBOX_LIMITS.maxCompileEmits} per script / ${SANDBOX_LIMITS.maxChartCompileRows} per chart; never on a floor with \`RepeatEvents\`). If any call fails, the entire package's compile batch rolls back!
- \`pev.native.trigger(eventType, floor, props)\` → \`boolean\` (Writable playback only; immediate one-shot).

| \`eventType\` | \`emitCompile\` | \`trigger\` (Live) | Accepted Properties | Compile-Only Properties | Constraints |
|---|---|---|---|---|---|
${NATIVE_ACTIONS.map(a => `| \`${a.type}\` | ${a.compilePhase ? 'Yes' : 'No'} | ${a.livePhase ? 'Yes' : 'No'} | ${a.properties.map(p => `\`${p}\``).join(', ')} | ${a.compileOnlyProperties.length ? a.compileOnlyProperties.map(p => `\`${p}\``).join(', ') : '—'} | ${a.constraints} |`).join('\n')}
`

// esbuild embeds the same declarations in the standalone MCP server.
declare const PEV_CONTRACT_TEXT: string
const declarations = typeof PEV_CONTRACT_TEXT !== 'undefined' ? PEV_CONTRACT_TEXT :
  ['Arbitration', 'Editor', 'Game', 'Lifecycle', 'Object', 'Output', 'Package', 'Storage'].map(name => {
    const folder = name === 'Object' || name === 'Package' ? name + 's' : name
    const file = new URL(`../../src/PEV.Contracts/${folder}/${name}Contracts.cs`, import.meta.url)
    return readFileSync(file, 'utf8').trim().replace(/\r\n/g, '\n')
  }).join('\n\n')

const NATIVE_CONTRACTS_MD = `# PEV ${CORE_VERSION} Native & Hybrid Tier — C# \`PEV.Contracts\` Reference

Native (\`tier: "native"\`) and Hybrid (\`tier: "hybrid"\`) packages compile a \`.NET Framework 4.8\` class library into \`runtime/<Name>.dll\`. PEV.Core executes native DLLs only after the user approves the package's **SHA-256 assembly fingerprint** once.

## 1. Studio Native Build Environment (\`buildNative: true\`)

When building via PEV Studio or MCP with \`build({ name, revision, buildNative: true })\`:
- Compile only reviewed sources. The temporary project isolates build inputs, but dotnet runs with the current user’s privileges. Importing a package grants no consent to compile or load it.
- Requires \`ADOFAI_GAME_DIR\` set to the ADOFAI installation root + .NET SDK with \`net48\` targeting pack.
- Compiles all \`*.cs\` files in the project's \`sources\` into the path declared in \`runtime.assembly\` (must be \`runtime/<Name>.dll\`).
- Automatically references **\`PEV.Contracts.dll\`** from the installed Core and all **\`UnityEngine*.dll\`** from \`Managed/\` (\`TargetFramework: net48\`, \`LangVersion: latest\`). When **\`PEV.Host.ADOFAI.dll\`** is present in the installed Core (or built in this repo), Studio also copies it to the isolated refs directory so package C# can reference concrete Host services; Contracts-only packages remain unaffected. Studio does NOT import this repository's \`PEV.EventSDK.props\`/helper sources automatically, so official NoiseField (which uses \`PEV.EventSDK.Visual\` helpers and extra Unity module references) still needs those dependencies supplied before it can be built solely through Studio.
- **Does NOT reference \`Assembly-CSharp.dll\` or \`0Harmony.dll\`** by default — use \`PEV.Contracts\` interfaces (and defensive reflection only if strictly needed for optional editor conveniences like \`tileSize\`/\`editorCollider\`).
- For external CLI builds in this repo, packages may optionally import \`src/PEV.EventSDK/PEV.EventSDK.props\` (source-included helpers: \`QuadVisualHelpers\`, \`CurveBaker\`, \`CubeLutParser\`, \`LiveScopeAnalyzer\`, \`ImGuiColorControls\`).

## 2. Entry Point & Optional Module Interfaces

\`\`\`csharp
// Signature outline only. See cookbook for a compilable implementation.
public sealed class MyModule : IPevEventModule /*, IExportAssetProvider, IPackageMigrator */
{
    public void Initialize(IPackageContext package, ICoreServices core); // core is always non-null; during offline export it is a restricted ExportScope (see below)
    public IEventRuntime CreateRuntime(IRuntimeSession session);         // Return null when session.IsCompileOnly if no compile work
    public IEditorPreviewSession CreateEditorPreview(IEditorHost editor);// Return null if no custom editor preview
    public IInspectorWidget CreateInspectorWidget(IEditorHost editor);   // Return null to use pure native ADOFAI inspector
    public void Dispose();
}
\`\`\`

- **\`IRuntimeSession\`**:
  - \`string ResourceOwnerId\` — **CRITICAL**: Unique per-runtime-instance scope token. ALWAYS pass this (never \`package.PackageId\`) to \`CameraPasses\`, \`CameraArbitrator\`, \`Audio\`, \`Overlays\`, \`Controls\`, \`Signals\`, and \`Judgment\` so short-lived compile runtimes or fault rollback never wipe a live runtime's resources!
  - \`bool IsCompileOnly\`, \`bool IsEditorPlaytest\`, \`int StartFloor\`, \`IReadOnlyList<IParamSnapshot> PackageInstances\`.
- **\`IEventRuntime : IDisposable\`**:
  - \`OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances)\`
  - \`OnSessionStart(IReadOnlyList<IParamSnapshot> instances)\`
  - \`OnTrigger(IParamSnapshot instance, TriggerContext ctx)\`
  - \`OnFrameUpdate(FrameContext ctx)\` / \`OnLateUpdate(FrameContext ctx)\`
  - \`OnPauseChanged(bool paused)\` / \`OnRewind(RewindContext ctx)\` / \`Dispose()\`
- **\`IExportAssetProvider\`** (optional, capability \`export.asset-provider\`):
  - \`IReadOnlyList<ExportAssetRequest> CollectExportAssets(IReadOnlyList<IParamSnapshot> instances)\`
  - Runs in an isolated read-only export context (even for disabled instances or sublevels). The module's \`Initialize(IPackageContext package, ICoreServices core)\` receives a **non-null** pair: the read-only \`ExportScope\` and its \`ScopedServices\` wrapper. In that context \`core.HasCapability("scope.export-only")\` is \`true\` and \`core.Capabilities\` contains only \`storage.v2\`, \`export.asset-provider\` and \`scope.export-only\`. \`core.Game\` is still a non-null scoped wrapper whose underlying game services are unavailable, so do not test \`core.Game == null\` or dereference game surfaces to detect export; check the capability and skip bundle/shader/GPU loads and runtime registration in \`Initialize\`. \`CollectExportAssets(instances)\` receives only the parameter snapshots. Normal runtime scopes do **not** advertise \`scope.export-only\`, and manifests must not list it in \`capabilities.required\` or \`capabilities.optional\` (the runtime and Studio validator reject it). Return an empty list for no sidecars; returning \`null\` or throwing aborts export! Note: \`File\` params already export automatically.
- **\`IPackageMigrator\`** (optional, capability \`migration.v2\`):
  - \`bool CanMigrate(string eventId, string fromVersion, string toVersion)\`
  - \`bool TryMigrate(string eventId, string fromVersion, string toVersion, IDictionary<string, object> parameters, out string error)\`

## 3. All 7 Host Surfaces on \`ICoreServices\` (+ \`Editor\`)

Check \`core.CoreVersion\`, \`core.ContractVersion\`, \`core.HostGameVersion\`, \`core.HasCapability(name)\`, and \`core.TryGetExtension<T>(out ext)\`.

1. **\`core.Game\` (\`IGameBridge\`)**:
   - \`Chart\` (\`IChartQuery\`): \`TileCount\`, \`BaseBpm\`, \`SongOffsetMs\`, \`TryGetTile\`, \`FloorToSeconds\`, \`SecondsToBeats\`, \`BeatsToSeconds\`, \`ResolveTargetFloor\`.
   - \`Clock\` (\`IConductorQuery\`): \`SongPositionSeconds\` (\`minusi\`), \`VisualSongPositionSeconds\` (\`minusv\`), \`DspTime\`, \`Beat\`, \`CurrentBpm\`, \`EffectivePitch\`, \`HasSongStarted\`, \`IsPaused\`.
   - \`Planets\` (\`IPlanetQuery\`): \`GetPlanets()\` → \`PlanetSnapshot(Index, WorldPosition, ViewportPosition, Radius, IsAnchor)\`.
   - \`PlayState\` (\`IPlayStateQuery\`): \`IsPlaying\`, \`IsPaused\`, \`IsInEditor\`, \`GetStats()\` → \`PlayStatsSnapshot\` (note: \`LiveScore\` is \`int?\` and currently \`null\` on ADOFAI; never assume non-zero \`Score\`).
   - \`Decorations\` (\`IDecorationQuery\`): \`TryGetByUid(uid, out DecorationTransformInfo)\`, \`FindByTag(tag)\` (returns empty on \`""\`).
   - \`Input\` (\`IInputQuery\`): \`AnyKeyDown\`, \`PressedKeyCount\`, \`IsKeyDown(KeyCode)\`, \`IsKeyHeld(KeyCode)\` (raw Unity frame state, zero gameplay side effects).
   - \`Signals\` (\`IGameSignals\`): \`Subscribe(ownerId, kind, handler)\` / \`SubscribeAll(ownerId, handler)\` for \`Hit\`, \`Miss\`, \`Beat\`, \`TileEnter\`, \`Checkpoint\`, \`Fail\`, \`Clear\`, \`Pause\`, \`Resume\`, \`Rewind\`, \`KeyPress\`.
   - \`Judgment\` (\`IJudgmentInterceptor\`): \`Register(ownerId, Action<JudgmentRequest> handler, priority)\`. Inspect \`Floor\`, \`TimeDiffSeconds\`, \`IsAngleApproximation\`, \`FloorBpm\`, \`ConductorPitch\`, \`NativeMargin\`; mutate \`MarginScale\` (recomputes native margin) or \`OverrideMargin\` (e.g. \`"Perfect"\`, \`"TooLate"\`). Exceptions roll back all writes from that interceptor.
   - \`Mutator\` (\`IGameMutator\`): \`TriggerNativeEvent\`, \`SetDecorationTransform(tag, ...)\`, \`SetDecorationTransformByUid(uid, ...)\` (\`opacity\` is unit \`[0, 1]\`), \`CreateHudText(text, normalizedPos, fontSize, color)\`.
2. **\`core.DecorationVisuals\` (\`IDecorationVisualHost\`)**:
   - \`MainCamera\`, \`UiCamera\`, \`TryGetVisual(uid, out DecorationVisualHandle)\`, \`TryProjectViewportRect(uid, cam, out Rect)\`.
   - \`DecorationVisualHandle\` exposes \`Uid\`, \`GameObject\`, \`Transform\` (pivot), \`NativeRenderer\` (\`SpriteRenderer\` on \`childTransform\` — **use \`NativeRenderer.transform\` to inherit native \`pivotOffset\`!**), \`SortingLayerId\`, \`SortingOrder\`, \`Depth\`, \`IsActive\`, \`IsVisible\`, \`Tint\`, \`Opacity\`.
3. **\`core.CameraPasses\` (\`ICameraPassHost\`)**:
   - \`RegisterPass(new CameraPassDescriptor(ownerId, passName, CameraTargetKind.Main|Ui, CameraPassStage.BeforePost|AfterPost|Overlay, order), (src, dst, ctx) => ...)\`.
   - *Boundary note*: Stages order PEV passes relative to each other inside PEV's \`OnRenderImage\`. Always \`Graphics.Blit(src, dst)\` if skipping work so the target isn't left uninitialized.
4. **\`core.CameraArbitrator\` (\`ICameraArbitrator\`)**:
   - \`AcquireAdditiveChannel(ownerId, priority)\` + \`SetAdditiveDelta(channel, CameraTransformDelta)\`.
5. **\`core.Audio\` (\`IAudioHost\`)**:
   - \`SongDspZeroTime\`, \`CurrentDspTime\`, \`SongPositionSeconds\`, \`EffectivePitch\`, \`IsSongPlaying\`, \`IsPaused\`, \`GetSongSpectrum\`.
   - \`CreateChannel(ownerId, name)\` → \`IManagedAudioChannel\` (\`SyncToSongTime\`, \`FollowSongPitch\`, auto pause/rewind/dispose).
   - \`RequestSongDuck(ownerId, gainMultiplier, priority)\` → \`IDisposable\` (minimum gain wins, survives rewind until disposed).
6. **\`core.Overlays\` (\`IOverlayHost\`)**:
   - \`GetOrCreateCanvas(sortingOrder)\`, \`CreateOverlayRoot(ownerId, name, sortingOrder)\`.
7. **\`core.Controls\` (\`IControlArbitrator\`)**:
   - \`SetOverride(ownerId, ControlKeys.*, value, priority)\`, \`TryGetEffective(key, out val)\`, \`ClearOwner(ownerId)\`.
8. **\`core.Editor\` (\`IEditorHost\`)** (Editor sessions only):
   - \`ResourceOwnerId\`, \`IsInEditor\`, \`IsPlayingInEditor\`, \`CurrentFloor\`, \`AllInstances\`, \`SelectedInstances\`.
   - **Undo/Redo**: ALWAYS wrap parameter or structural writes inside \`using (editor.BeginTransaction("Label"))\`! For continuous drags, hold ONE transaction for the full drag gesture and commit on mouse up.
   - Structural ops (capability \`editor.structural-ops\`): \`CreateInstance\`, \`DeleteInstance\`, \`MoveInstance\`, \`DuplicateInstances\`, \`SelectInstances\`, \`SetTag\`, \`SetEnabled\`, \`NotifyPreviewDirty\`, \`ReportDiagnostic\`.

## 4. \`IPackageContext\` & \`IVirtualAssets\`

- \`package.PackageId\`, \`Version\`, \`ChartDirectory\`, \`CacheDirectory\`, \`AssemblySha256\`, \`Log\` (\`Info/Warn/Error\`), \`Settings\` (\`GetBool\`), \`ResolveChartFile(relativePath)\`.
- \`package.Assets\`: \`Exists\`, \`ReadAllBytes\`, \`ReadAllText\`, \`OpenRead\`, \`LoadAssetBundle\`, \`LoadTexture(path, TextureLoadOptions)\` (assets automatically released on package unload).

## 5. Native Decoration Best Practices (\`kind: "decoration"\`)

- **\`100% × 100% = 1×1 tile\`**: Multiply \`lossyScale\` by \`tileSize\` (default \`1.5f\` world units for standard ADOFAI Long tiles) and assign a transparent \`(tileSize*100) × (tileSize*100) @ 100 PPU\` \`Sprite\` to \`vis.NativeRenderer.sprite\` so ADOFAI's native white selection box & gizmos align 1:1 with your rendered effect.
- **\`pivotOffset\` inheritance**: Read world position/axes from \`vis.NativeRenderer != null ? vis.NativeRenderer.transform : vis.Transform\`.
- **Unclipped viewport projection**: When projecting a rotated or partially offscreen decoration (like BlackHole or NoiseField), project its 4 world corners or center+half-axes with \`cam.WorldToViewportPoint\` instead of \`TryProjectViewportRect\` (which returns an axis-aligned viewport-clamped AABB).
- **Per-depth rendering**: Group custom fullscreen render layers by \`(SortingLayerId, SortingOrder, UnityLayer)\` and mount child quads under a \`UnityEngine.Rendering.SortingGroup\` so layers never collide with adjacent depths.

## 6. Non-Event Chart Objects (\`objects.v1\`, Standalone UMM Mods Only)

Separate UMM mods (not \`.event\` archives) can store chart-attached non-event data via \`ObjectModules.Register("ModId/type", session => ...)\` using \`IObjectSession\` (\`Records\`, \`Revision\`, \`TryCommit\`, \`ObjectAsset\`).

## 7. v3.0.0 LTS Trust, Revocation, Native-Field & Resource Boundaries

- **TrustGate scope:** native DLLs execute in-process with the user's privileges only after the user approves the package's DLL-set SHA-256 fingerprint. Trust is first-use TOFU over the \`runtime/**/*.dll\` byte set only; it does not cover scripts, assets, manifest entry declarations, authors or the package as a whole. The same DLL-set digest shares one approval. There is no publisher signature, SBOM or provenance attestation.
- **Revocation:** revoking removes the persisted trust record, but it takes full effect only on the next load/restart. Assemblies already loaded at runtime cannot be unloaded, so revocation is not an immediate kill switch and does not stop an active module mid-session.
- **Native field boundary:** the host no longer force-hides \`decorationImage\`/\`maskingTarget\` on ordinary carriers. Official BlackHole (\`blendMode/maskingType/maskingTarget\`), Video (\`maskingType/maskingTarget/syncFloorDepth\`) and NoiseField (\`blendMode\`) use \`hideNative\` because their custom renderers do not implement those native semantics. Do not claim all native fields are returned.
- **Official module resource limits (v3.0.0 LTS):**
  - **ColorGrading:** LUT single file ≤ 16 MiB; LUT cache 8 entries / 12 MiB estimated; 8 active layers per module.
  - **Video:** FFmpeg global concurrency 2, queue 16, queue wait 60 s; cache 64 entries / 256 MiB; RT per surface ≤ 8,294,400 pixels (larger sources downscaled); global 8 RTs / 128 MiB estimated; 16 surfaces per session; only \`ffmpeg\` resolved from trusted absolute entries of the system PATH.
  - **NoiseField:** 12 depth layers globally; 256 MiB estimated render-texture budget process-wide.
- **Script sandbox (for hybrid modules' JS half):** 32 MiB per engine, 256 MiB aggregate memory with at most 8 concurrently admitted engines, 2000 ms aggregate CPU per rolling 5000 ms window, \`Atomics\`/\`SharedArrayBuffer\` unavailable. Studio/MCP never executes package JavaScript; there is no \`simulate_script\` tool or opt-in switch.
- These caps are bounded best-effort budgets for the official modules and the script sandbox; they do not sandbox trusted third-party native code.
`

const STUDIO_WORKFLOW_MD = `# PEV Studio (${STUDIO_VERSION}) — MCP & Visual Graph Authoring Protocol

PEV Studio \`${STUDIO_VERSION}\` LTS is the companion MCP server and in-game F8 editor mod for authoring, statically validating, previewing graphs, and packing \`.event\` archives without touching ADOFAI's live chart file. The MCP server exposes 15 tools, 2 prompts and 6 resources and never executes package JavaScript.

## 1. Golden MCP Authoring Loop

1. **Discover**: Call \`get_capabilities\` (and \`get_reference(topic)\` for the exact tier/API you need).
2. **Align Intent**: Clarify carrier kind, tier, timing model, and visual behavior with the user before writing code.
3. **Create or Import**:
   - \`create_project({ name, packageId, template })\` — templates: \`pulse\`, \`shake\`, \`spectrum\`, \`blank\`, \`showcase\`.
   - Or \`import_package({ name, example })\` — clone any of the 7 sealed official \`.event\` packages as a starting point!
4. **Edit Transactionally (Optimistic Concurrency)**:
   - Every write (\`apply_changes\`, \`undo\`, \`redo\`, \`add_asset\`, \`build\`) MUST pass the latest \`revision\` returned by the previous response (or \`open_project\`).
   - On \`REVISION_CONFLICT\`, call \`open_project\`, inspect what changed (e.g., user edited in F8 Studio), merge carefully, and retry.
   - Use \`apply_changes({ name, revision, changes, dryRun: true })\` first to inspect JSON Pointer \`diff\` and \`diagnostics\` before committing (\`dryRun: false\`).
5. **Verify & Pack**:
   - Call \`validate({ name })\` — checks manifest schema 2 rules, JS syntax, AND static zero-execution \`pev.*\` API usage (blocks nonexistent \`pev.*\` calls, unsupported native actions/properties, and warns on control key / callback typos). Must have zero \`severity: "error"\` diagnostics. \`Enum:\` parameters are verified only against a local host enum catalog explicitly configured via \`PEV_HOST_ENUMS_PATH\` in the MCP server environment; no catalog is bundled or auto-discovered, and without one \`Enum:\` checks fail closed as unverifiable while non-Enum checks still run.
   - For graph-backed events, call \`simulate_graph\` (numeric frame check) and \`compile_graph\` (inspect generated JS).
   - \`simulate_script\` is **not provided in v3.0.0 LTS (the 15-tool MCP surface does not ship it)**: the MCP server never executes package JavaScript, and there is no Node \`vm\` script-simulation tool, opt-in switch, or environment variable that enables one. Do not call or request it. Use static \`validate\` checks and \`simulate_graph\` (numeric visual graph preview only); runtime script behavior and real Jint timing still require an in-game playtest.
   - Call \`build({ name, revision, buildNative })\` — returns \`output\` path, \`size\`, \`contentSha256V1\`, and (for native/hybrid) \`sha256\`. Enable \`buildNative: true\` ONLY for trusted C# sources with \`ADOFAI_GAME_DIR\` set.
6. **In-Game Test**: User clicks **「重新载入 / 同步 MCP」** inside F8 PEV Studio, installs to a saved test chart, approves native SHA-256 fingerprint if native/hybrid, inserts onto a tile, and plays natively.

## 2. All 13 \`apply_changes\` Operations

| \`op\` | Required Fields | Behavior |
|---|---|---|
| \`package\` | \`fields: object\` | Shallow-merges top-level \`manifest\` fields (\`version\`, \`runtime\`, \`capabilities\`, \`settings\`, \`name\`, \`icon\`). |
| \`manifest\` | \`manifest: object\` | Replaces the entire \`manifest\` object atomically. |
| \`addEvent\` | \`id\`, \`template\` (\`pulse\`\\|\`shake\`\\|\`spectrum\`\\|\`blank\`) | Adds a new script event + initial graph (requires \`script\` or \`hybrid\` tier). |
| \`removeEvent\` | \`id\` | Removes an event and its graph (cannot remove the last remaining event). |
| \`event\` | \`id\`, \`fields: object\` | Shallow-merges fields onto event \`id\` (supports renaming \`id\`; \`preferredSlot: null\` clears slot). |
| \`parameter\` | \`id\`, \`name\`, \`fields: object\`, \`replace?: bool\` | Adds or updates parameter \`name\` on event \`id\`. Renaming \`fields.name\` auto-updates graph \`param\` nodes and \`showIf\`/\`hideIf\` references! |
| \`removeParameter\` | \`id\`, \`name\` | Deletes parameter \`name\` from event \`id\`. |
| \`graph\` | \`id\`, \`graph: { nodes } \\| null\` | Replaces an event's Visual Graph, or sets \`graph: null\` to **detach** the graph into editable handwritten JS in \`sources\`. |
| \`node\` | \`id\`, \`node: { id, type, x, y, inputs }\` | Upserts a Visual Graph node. |
| \`removeNode\` | \`id\`, \`nodeId\` | Deletes a node and strips dangling links from other nodes. |
| \`connect\` | \`id\`, \`from\`, \`to\`, \`input\` | Connects output of node \`from\` to input socket \`input\` of node \`to\`. |
| \`source\` | \`path\`, \`text\` | Writes a UTF-8 text source file (e.g. \`script/main.js\`, \`native/MyModule.cs\`, \`assets/fx.shader\`). JS files are syntax-checked on save. |
| \`removeFile\` | \`path\` | Removes a file from \`sources\` or \`assets\`. |

*Note on binary assets (\`add_asset\`)*: Binary files (PNG icons, AssetBundles, textures) are immutable once written because undo history may reference them. To replace a binary asset, remove the old path and add under a new path (or keep identical bytes).

## 3. All 17 Visual Graph Nodes (\`tier: "script"\`)

Graph inputs accept either a literal (\`number\` or 6/8-hex \`color\` string) or a wire \`{ "node": "<sourceNodeId>" }\`. Output socket is \`number\`, \`color\`, or \`effect\`.

| Node Type | Category | Inputs (Defaults) | Output |
|---|---|---|---|
${Object.entries(catalog).map(([type, spec]) => `| \`${type}\` | ${spec.category} | ${Object.entries(spec.inputs).map(([k, v]) => `\`${k}=${JSON.stringify(v)}\``).join(', ') || '—'} | \`${spec.output}\` |`).join('\n')}

- **Detaching to custom JS**: Visual Graphs are ideal for quick camera/overlay/spectrum effects. Whenever an event needs \`onCompile\`, \`pev.controls\`, \`pev.native.trigger\`, \`pev.decoration\`, \`onEditorPreview\`, or custom branching/state machines, detach the graph (\`{ "op": "graph", "id": "<eventId>", "graph": null }\`) and write \`script/main.js\` directly via \`op: "source"\`!
`

const COOKBOOK_MD = `# PEV ${CORE_VERSION} LTS — Minimal Templates & Top 14 Pitfalls

Templates target the released PEV v3.0.0 LTS (2027-01-02). Studio/MCP never executes package JavaScript: there is no \`simulate_script\` tool, no Node \`vm\` script-simulation tool and no opt-in environment variable. Runtime behavior must be verified by an in-game playtest.

## 1. Minimal Action Script (\`tier: "script"\`, Zero Trust Prompt)

\`\`\`js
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
\`\`\`

## 2. Minimal Native Module Pattern (\`tier: "native"\`)

\`\`\`csharp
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
\`\`\`

## 3. Top 14 Pitfalls to Avoid (v3.0.0 LTS Release Checklist)

1. **Passing \`package.PackageId\` instead of \`session.ResourceOwnerId\`**: Temporary compile runtimes dispose right after \`ApplyEventsToFloors\`; sharing \`PackageId\` will wipe the main runtime's passes/audio/signals!
2. **Putting \`editor.*\` or \`export.*\` in \`capabilities.required\`**: Causes the entire package to refuse activation in gameplay! Put them in \`capabilities.optional\` and guard with \`core.HasCapability(...)\`.
3. **Putting non-storage capabilities in a \`script\` package's \`capabilities.required\`**: Script packages may only require \`storage.*\` or \`runtime.stable-floor-order\`.
4. **Firing \`pev.native.trigger\` when \`ctx.isStartReplay\` is \`true\`**: Reopening/checkpointing replays past events to rebuild sustained state; never burst old one-shot flashes.
5. **Passing \`angleOffset\` or \`eventTag\` to live \`pev.native.trigger\`**: Rejected! Those properties are compile-only (\`emitCompile\`).
6. **Emitting \`SetConditionalEvents\` on a floor that already has one, or emitting anything on a \`RepeatEvents\` floor**: Rejects and rolls back the entire package's compile batch!
7. **Non-empty \`decoration.defaultTag\`**: Violates iron rule #2 and fails validation/packing.
8. **Putting custom \`groups\` on \`kind: "decoration"\`**: ADOFAI's native \`AddDecoration\` panel ignores unknown groups; omit \`group\` on decoration params and rely on \`order\`.
9. **Using \`vis.Transform\` instead of \`vis.NativeRenderer.transform\` on decorations**: \`vis.Transform\` is the pivot and ignores ADOFAI's native \`pivotOffset\`; \`vis.NativeRenderer.transform\` (\`childTransform\`) includes \`pivotOffset\`.
10. **Using \`TryProjectViewportRect\` for rotated or edge-crossing decorations**: It returns a viewport-clamped axis-aligned AABB, inflating rotated radii and clipping offscreen centers. Project the 4 world corners or center+axes with \`cam.WorldToViewportPoint\` instead.
11. **Opening a new \`BeginTransaction\` on every \`OnGUI\` drag frame**: Creates dozens of Undo steps for a single drag! Open ONE transaction on MouseDown and dispose it on MouseUp/release.
12. **Mutating parameters inside \`IInspectorWidget\` without \`TrySet\`**: Use \`TrySet\` + \`editor.ReportDiagnostic\` so invalid writes never trip and kill the whole widget.
13. **Forgetting \`HideFlags.HideAndDontSave\` on runtime \`Texture2D\` / \`Mesh\` / \`Material\` / \`GameObject\`**: Causes resource leaks across scene reloads; always destroy owned Unity objects in \`Dispose()\`.
14. **Assuming \`PlayStatsSnapshot.Score\` is populated**: ADOFAI does not expose a native score; \`LiveScore\` is \`null\` and \`Score\` is \`0\`. Use \`Combo\`, \`Accuracy\`, \`XAccuracy\`, \`Progress\`, and \`MissCount\` instead.

> **v3.0.0 LTS boundaries:** no script simulation exists (MCP never executes package JS; no Node \`vm\` tool or opt-in); TrustGate is first-use SHA-256 TOFU over \`runtime/**/*.dll\` only and revocation takes full effect on the next load/restart (loaded assemblies cannot be unloaded mid-session); official BlackHole/Video/NoiseField hide the native fields listed in the overview because their custom renderers do not implement them; static \`Enum:\` validation requires a user-generated local host enum catalog passed via \`PEV_HOST_ENUMS_PATH\` or \`--host-enums\`; script aggregate limits are 256 MiB / at most 8 concurrent engines and 2000 ms CPU per rolling 5000 ms window.
`

export interface SpecDocument {
  topic: SpecTopic
  uri: string
  title: string
  summary: string
  markdown: string
  data: Record<string, unknown>
}

export const SPEC_DOCUMENTS: Record<SpecTopic, SpecDocument> = {
  overview: {
    topic: 'overview',
    uri: 'pev://spec/overview',
    title: `PEV ${CORE_VERSION} LTS Architecture, Iron Rules & Intent Decision Matrix`,
    summary: 'Start here: 6 iron rules, user-intent-to-architecture decision matrix, 7 sealed examples, all 14 core capabilities, and v3.0.0 LTS security, trust and resource boundaries.',
    markdown: OVERVIEW_MD,
    data: {
      coreVersion: CORE_VERSION,
      contractVersion: CONTRACT_VERSION,
      manifestSchema: MANIFEST_SCHEMA,
      studioVersion: STUDIO_VERSION,
      capabilities: CAPABILITIES,
      intentMatrix: INTENT_MATRIX,
      examples: EXAMPLE_INDEX,
    },
  },
  manifest: {
    topic: 'manifest',
    uri: 'pev://spec/manifest',
    title: 'PEV Schema 2 manifest.json Specification',
    summary: 'Complete schema 2 manifest format, all 14 parameter types, Choice/showIf/hideIf rules, decoration options, reserved names, ZIP limits and the local-only host enum catalog rule.',
    markdown: MANIFEST_MD,
    data: {
      schema: MANIFEST_SCHEMA,
      categories: CATEGORIES,
      paramTypes: PARAM_TYPES,
      reservedParams: RESERVED_PARAMS,
      reservedDecorationParams: RESERVED_DECORATION_PARAMS,
      decorationPassthroughParams: DECORATION_PASSTHROUGH_PARAMS,
      limits: {
        maxPackageEntries: SANDBOX_LIMITS.maxPackageEntries,
        maxPackageMiB: SANDBOX_LIMITS.maxPackageMiB,
        maxManifestMiB: SANDBOX_LIMITS.maxManifestMiB,
        maxScriptMiB: SANDBOX_LIMITS.maxScriptMiB,
        maxIconMiB: SANDBOX_LIMITS.maxIconMiB,
        maxAssemblyMiB: SANDBOX_LIMITS.maxAssemblyMiB,
        maxRuntimeDlls: SANDBOX_LIMITS.maxRuntimeDlls,
      },
    },
  },
  'script-api': {
    topic: 'script-api',
    uri: 'pev://spec/script-api',
    title: `PEV ${CORE_VERSION} JavaScript Sandbox API (pev.*)`,
    summary: 'Complete light-tier JS API: all 9 callbacks, all 21 pev.* methods, all 10 ControlKeys, all 3 whitelisted native actions, and exact sandbox budgets.',
    markdown: SCRIPT_API_MD,
    data: {
      callbacks: SCRIPT_CALLBACKS,
      signatures: SCRIPT_SIGNATURES,
      controlKeys: CONTROL_KEYS,
      nativeActions: NATIVE_ACTIONS,
      sandboxLimits: SANDBOX_LIMITS,
    },
  },
  'native-contracts': {
    topic: 'native-contracts',
    uri: 'pev://spec/native-contracts',
    title: `PEV ${CORE_VERSION} Native C# PEV.Contracts Reference`,
    summary: 'Complete C# IPevEventModule API across all 7 host surfaces, ResourceOwnerId isolation, Studio net48 native build rules, decoration 100%=1x1 tile convention, objects.v1, and v3.0.0 LTS trust/revocation/resource boundaries.',
    markdown: NATIVE_CONTRACTS_MD + '\n## ABI declarations by file (reference only)\n\n```csharp\n' + declarations + '\n```\n',
    data: {
      targetFramework: 'net48',
      capabilities: CAPABILITIES,
      controlKeys: CONTROL_KEYS,
      surfaces: ['Game', 'DecorationVisuals', 'CameraPasses', 'CameraArbitrator', 'Audio', 'Overlays', 'Controls', 'Editor'],
      optionalModuleInterfaces: ['IExportAssetProvider', 'IPackageMigrator'],
      decorationUnitTileSizeDefault: 1.5,
    },
  },
  'studio-workflow': {
    topic: 'studio-workflow',
    uri: 'pev://spec/studio-workflow',
    title: `PEV Studio ${STUDIO_VERSION} MCP & Visual Graph Workflow`,
    summary: 'Revision concurrency protocol, dryRun diffing, all 13 apply_changes operations, all 17 Visual Graph nodes, asset immutability, 15-tool MCP surface, and build/playtest flow.',
    markdown: STUDIO_WORKFLOW_MD,
    data: {
      studioVersion: STUDIO_VERSION,
      templates: ['pulse', 'shake', 'spectrum', 'blank', 'showcase'],
      changeOps: ['package', 'manifest', 'addEvent', 'removeEvent', 'event', 'parameter', 'removeParameter', 'graph', 'node', 'removeNode', 'connect', 'source', 'removeFile'],
      nodes: catalog,
    },
  },
  cookbook: {
    topic: 'cookbook',
    uri: 'pev://spec/cookbook',
    title: `PEV ${CORE_VERSION} Copy-Ready Templates & Top 14 Pitfalls`,
    summary: 'Production-ready minimal JS and C# module templates plus the 14 most common mistakes to check before shipping a .event package.',
    markdown: COOKBOOK_MD,
    data: {
      pitfallCount: 14,
      examples: EXAMPLE_INDEX,
    },
  },
}

export function getSpecDocument(topic: SpecTopic): SpecDocument {
  return SPEC_DOCUMENTS[topic]
}

export function renderCompleteSpecMarkdown(): string {
  const header = [
    `# ADOFAI Custom Events (PEV ${CORE_VERSION} LTS) — AI & MCP Authoring Specification`,
    '',
    `> Generated from \`studio/shared/spec.ts\` with selected parity checks against released \`PEV.Core ${CORE_VERSION}\` LTS & \`PEV.Contracts\` ABI v${CONTRACT_VERSION} (Contract 1, released 2027-01-02).`,
    `> Feed this document to any AI coding assistant, or connect your AI client to the \`pev-studio\` MCP server (\`Mods/PEV.Studio/studio/server/mcp.mjs\`) to create, statically validate, preview graphs, and pack \`.event\` packages end-to-end. The MCP server never executes package JavaScript.`,
    '',
    '## Table of Contents',
    ...SPEC_TOPICS.map((t, i) => `${i + 1}. [${SPEC_DOCUMENTS[t].title}](#section-${i + 1}-${t})`),
    '',
    '---',
    '',
  ].join('\n')

  const body = SPEC_TOPICS.map((t, i) => {
    const doc = SPEC_DOCUMENTS[t]
    return `<a id="section-${i + 1}-${t}"></a>\n\n${doc.markdown.trim()}\n`
  }).join('\n---\n\n')

  return header + body
}

export function renderLlmsTxt(): string {
  return `# ADOFAI Custom Events (PEV ${CORE_VERSION} LTS + PEV Studio ${STUDIO_VERSION})

> The released v3.0.0 LTS (2027-01-02) feature-agnostic custom event micro-core (\`PEV.Core ${CORE_VERSION}\`) and companion event editor + MCP server (\`PEV.Studio ${STUDIO_VERSION}\`) for *A Dance of Fire and Ice* (ADOFAI). All custom events are self-contained \`.event\` ZIP archives (schema 2); Contract 1, ABI v2 and MCP tools/prompts/resources are additive-only, while Core/Host internals are not frozen.

## Core Specifications (Read These First)

- [AI & MCP Event Authoring Specification](docs/AI-EVENT-SPEC.md): Reference including the C# declarations, all 14 capabilities, manifest schema 2, all 14 parameter types, JS \`pev.*\` sandbox API, all 10 \`ControlKeys\`, whitelisted native events, C# \`PEV.Contracts\` 7 host surfaces, v3.0.0 LTS security/trust/resource boundaries, Studio MCP workflow, copy-ready templates, and 14 pitfalls.
- [PEV Studio & MCP Setup Guide](studio/README.md): Installing the release artifact \`PEV.Studio-3.0.0.zip\` (the standalone dev build is \`studio/dist/PEV.Studio.zip\`), configuring \`pev-studio\` stdio MCP server, and in-game F8 playtesting.
- [Host Enum Catalog](docs/HOST-ENUM-CATALOG.md): local-only \`Enum:\` validation catalog generated from the user's own legal game installation with \`tools/HostEnumCatalog\` (source bundled inside \`PEV.Studio/tools/HostEnumCatalog/\` with zero game data); no catalog is ever committed or shipped. Pass it explicitly via \`PEV_HOST_ENUMS_PATH\` or \`--host-enums\`; without one, \`Enum:\` checks fail closed while non-Enum validation still runs. Public CI uses a synthetic fixture.
- [Full-Feature Hybrid Showcase](studio/SHOWCASE.md): End-to-end reference of a hybrid JS + C# package demonstrating parameter types and optional contracts.
- [Historical Event Development Guide](docs/EVENT-DEVELOPMENT-GUIDE.md): historical 2.x notes; superseded by this specification and the current Translator Contract, not a quick-start for 3.0.
- [Historical LTS decision & verification](docs/LTS-DECISION.md): historical ABI discussion; not the current Translator Contract.

## MCP Server (\`pev-studio\`)

Connect any MCP-compatible AI client via stdio to \`Mods/PEV.Studio/studio/server/mcp.mjs\` (or \`cd studio && npm run --silent mcp\` in-repo):

- **Discovery & Specs**: \`get_capabilities\`, \`get_reference(topic)\` (\`overview\` | \`manifest\` | \`script-api\` | \`native-contracts\` | \`studio-workflow\` | \`cookbook\`), MCP Resources \`pev://spec/*\`, and MCP Prompts \`design_event\` & \`audit_event\`.
- **Transactional Authoring**: 15 tools — \`list_projects\`, \`open_project\`, \`create_project\`, \`import_package\`, \`apply_changes\` (with \`dryRun\` diff preview), \`undo\`, \`redo\`, \`read_source\`, \`add_asset\`, \`validate\` (manifest + zero-execution static \`pev.*\` API checks), \`simulate_graph\` (numeric graph preview only), \`compile_graph\`, \`build\`, plus discovery tools \`get_capabilities\` and \`get_reference\`; 2 prompts and 6 resources. The MCP server never executes package JavaScript; no script-simulation tool, Node \`vm\` tool or opt-in environment variable is provided.

## Sealed Official Example Packages (\`template-events/\`)

${EXAMPLE_INDEX.map(e => `- \`template-events/${e.file}\` (\`${e.tier}\`): ${e.demonstrates}`).join('\n')}
`
}
