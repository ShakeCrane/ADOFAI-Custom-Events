import { createContext, Script } from 'node:vm'
import type { EventDef } from '../shared/model.js'
import { isAcceptedNativeProperty } from '../shared/script-check.js'
import { CONTROL_KEYS, SANDBOX_LIMITS, SCRIPT_CALLBACKS } from '../shared/spec.js'

export interface SimulateScriptOptions {
  scriptSource: string
  event: EventDef
  packageFiles?: ReadonlySet<string>
  params?: Record<string, unknown>
  floor?: number
  tileCount?: number
  bpm?: number
  durationSeconds?: number
  stepSeconds?: number
  spectrum?: number[]
  testStartReplay?: boolean
  testPause?: boolean
  testEditorPreview?: boolean
}

export interface SimulatedBox {
  key: string
  x: number
  y: number
  width: number
  height: number
  alpha: number
  color: string
  visible: boolean
}

export interface SimulatedCamera {
  dx: number
  dy: number
  rotation: number
  zoom: number
}

export interface SimulatedFrame {
  songPosition: number
  floor: number
  camera: SimulatedCamera
  visibleBoxCount: number
  boxes: SimulatedBox[]
  controls: Record<string, unknown>
  decoShaderCount: number
}

export interface SimulateScriptReport {
  ok: boolean
  eventId: string
  kind: 'action' | 'decoration'
  callbacksFound: string[]
  errors: { stage: string; message: string }[]
  warnings: { code: string; message: string }[]
  compile: {
    ran: boolean
    emitted: { floor: number; type: string; props: Record<string, unknown> }[]
    rejected: boolean
    rejectedReasons: string[]
  }
  play: {
    frameCount: number
    peakVisibleBoxes: number
    nativeTriggers: { floor: number; type: string; props: Record<string, unknown> }[]
    rejectedNativeTriggers: string[]
    finalControls: Record<string, unknown>
    sampledFrames: SimulatedFrame[]
  }
  rewindCheck: {
    clean: boolean
    postRewindVisibleBoxes: number
    postRewindCamera: SimulatedCamera
    postRewindControls: Record<string, unknown>
    postRewindDecoShaders: number
  }
  startReplayCheck: {
    ran: boolean
    nativeTriggerFired: boolean
  }
  editorPreview: {
    ran: boolean
    visibleBoxCount: number
    camera: SimulatedCamera
  }
  logs: string[]
}

const IDENTITY_CAMERA: SimulatedCamera = { dx: 0, dy: 0, rotation: 0, zoom: 1 }
const HEX_COLOR = /^#?(?:[0-9a-f]{6}|[0-9a-f]{8})$/i
const CONTROL_KEY_TYPES = new Map(CONTROL_KEYS.map(k => [k.key, k.type]))

function safeNum(v: unknown, fallback = 0): number {
  const n = Number(v)
  return Number.isFinite(n) ? n : fallback
}

function normalizeControlValue(key: string, raw: unknown): { valid: boolean; value: unknown } {
  const kind = CONTROL_KEY_TYPES.get(key)
  if (!kind) return { valid: true, value: raw } // Opaque package-defined key
  if (raw == null) return { valid: false, value: null }
  if (kind === 'bool') {
    if (typeof raw === 'boolean') return { valid: true, value: raw }
    if (typeof raw === 'string') {
      if (/^true$/i.test(raw)) return { valid: true, value: true }
      if (/^false$/i.test(raw)) return { valid: true, value: false }
      return { valid: false, value: null }
    }
    const n = Number(raw)
    return Number.isFinite(n) ? { valid: true, value: n !== 0 } : { valid: false, value: null }
  }
  const n = Number(raw)
  if (!Number.isFinite(n)) return { valid: false, value: null }
  if (key === 'audio.hitsoundVolume') return { valid: true, value: Math.max(0, Math.min(1, n)) }
  return { valid: true, value: Math.max(0.05, Math.min(20, n)) }
}

function validateNativeCall(
  tileCount: number,
  floor: number,
  type: string,
  props: unknown,
  immediate: boolean,
): { ok: true; props: Record<string, unknown> } | { ok: false; reason: string } {
  if (!Number.isInteger(floor) || floor < 0 || floor >= tileCount) {
    return { ok: false, reason: `floor ${floor} out of range [0, ${tileCount - 1}]` }
  }
  if (immediate ? (type !== 'Flash' && type !== 'Bloom') : (type !== 'Flash' && type !== 'Bloom' && type !== 'SetConditionalEvents')) {
    return { ok: false, reason: `unsupported native action "${type}" in ${immediate ? 'live trigger' : 'compile'} phase` }
  }
  if (props !== undefined && (typeof props !== 'object' || props === null || Array.isArray(props))) {
    return { ok: false, reason: 'properties must be a plain object' }
  }
  const obj = (props ?? {}) as Record<string, unknown>
  const entries = Object.entries(obj)
  if (entries.length > 32) return { ok: false, reason: 'too many properties (> 32)' }
  const clean: Record<string, unknown> = {}
  for (const [key, val] of entries) {
    if (!isAcceptedNativeProperty(type, key, immediate) || val == null) {
      return { ok: false, reason: `unsupported or null property "${key}" on ${type}` }
    }
    if (key === 'duration') {
      const n = Number(val)
      if (!Number.isFinite(n) || n < 0 || n > 4096) return { ok: false, reason: `invalid duration ${val}` }
    } else if (key === 'angleOffset') {
      const n = Number(val)
      if (!Number.isFinite(n) || Math.abs(n) > 360000) return { ok: false, reason: `invalid angleOffset ${val}` }
    } else if (key === 'startOpacity' || key === 'endOpacity' || key === 'threshold' || key === 'intensity') {
      const n = Number(val)
      if (!Number.isFinite(n) || n < 0 || n > 100) return { ok: false, reason: `invalid ${key} ${val} (expected 0..100)` }
    } else if (key === 'startColor' || key === 'endColor' || key === 'color') {
      if (typeof val !== 'string' || !HEX_COLOR.test(val)) return { ok: false, reason: `invalid hex color "${val}" for ${key}` }
    } else if (key === 'enabled') {
      if (typeof val !== 'boolean') return { ok: false, reason: `enabled must be boolean` }
    } else if (key === 'plane') {
      if (val !== 'Foreground' && val !== 'Background') return { ok: false, reason: `invalid Flash plane "${val}"` }
    }
    clean[key] = val
  }
  return { ok: true, props: clean }
}

interface PhaseState {
  writable: boolean
  compileOnly: boolean
  songPosition: number
  currentFloor: number
  paused: boolean
  started: boolean
  camera: SimulatedCamera
  hasCamera: boolean
  boxes: Map<string, SimulatedBox>
  controls: Map<string, { value: unknown; priority: number }>
  decoShaders: Set<string>
  emits: { floor: number; type: string; props: Record<string, unknown> }[]
  conditionalFloors: Set<number>
  compileRejected: boolean
  compileRejectReasons: string[]
  nativeTriggers: { floor: number; type: string; props: Record<string, unknown> }[]
  rejectedNativeTriggers: string[]
  missingBundles: Set<string>
  logs: string[]
}

function createSandboxInstance(
  source: string,
  opts: {
    compileOnly: boolean
    tileCount: number
    bpm: number
    spectrum: number[]
    packageFiles?: ReadonlySet<string>
    logs: string[]
  },
) {
  const secPerBeat = 60 / opts.bpm
  const state: PhaseState = {
    writable: !opts.compileOnly,
    compileOnly: opts.compileOnly,
    songPosition: 0,
    currentFloor: 0,
    paused: false,
    started: true,
    camera: { ...IDENTITY_CAMERA },
    hasCamera: false,
    boxes: new Map(),
    controls: new Map(),
    decoShaders: new Set(),
    emits: [],
    conditionalFloors: new Set(),
    compileRejected: false,
    compileRejectReasons: [],
    nativeTriggers: [],
    rejectedNativeTriggers: [],
    missingBundles: new Set(),
    logs: opts.logs,
  }

  const pev = Object.freeze({
    log(message: unknown) {
      if (state.logs.length < 64) state.logs.push(String(message).slice(0, 512))
    },
    clock() {
      return {
        songPosition: state.songPosition,
        visualPosition: state.songPosition,
        dspTime: 10 + state.songPosition,
        beat: state.songPosition / secPerBeat,
        bpm: opts.bpm,
        pitch: 1,
        started: state.started,
        paused: state.paused,
      }
    },
    chart: Object.freeze({
      info() {
        return { tileCount: opts.tileCount, baseBpm: opts.bpm, songOffsetMs: 0 }
      },
      floorToSeconds(f: unknown) {
        const clamped = Math.max(0, Math.min(opts.tileCount - 1, Math.trunc(safeNum(f))))
        return clamped * secPerBeat
      },
      beatsToSeconds(b: unknown) {
        return safeNum(b) * secPerBeat
      },
      secondsToBeats(s: unknown) {
        return safeNum(s) / secPerBeat
      },
      resolveTargetFloor(src: unknown, rel: unknown, off: unknown) {
        const s = Math.trunc(safeNum(src))
        const o = Math.trunc(safeNum(off))
        const r = String(rel || 'ThisTile').toLowerCase()
        const base = r === 'start' ? 0 : r === 'end' ? opts.tileCount - 1 : s
        return Math.max(0, Math.min(opts.tileCount - 1, base + o))
      },
      getTile(f: unknown) {
        const idx = Math.trunc(safeNum(f, -1))
        if (idx < 0 || idx >= opts.tileCount) return null
        return { floor: idx, x: idx * 1.5, y: 0, bpm: opts.bpm, time: idx * secPerBeat, midspin: false, reversed: false }
      },
    }),
    camera: Object.freeze({
      setDelta(dx: unknown, dy: unknown, rot: unknown, zoom?: unknown) {
        if (!state.writable) return
        const z = zoom == null ? 1 : safeNum(zoom, 1)
        state.camera = {
          dx: safeNum(dx),
          dy: safeNum(dy),
          rotation: safeNum(rot),
          zoom: z > 0.05 && z < 20 ? z : 1,
        }
        state.hasCamera = true
      },
      clearDelta() {
        if (!state.writable) return
        state.camera = { ...IDENTITY_CAMERA }
        state.hasCamera = false
      },
    }),
    native: Object.freeze({
      trigger(type: unknown, floor: unknown, props?: unknown) {
        if (!state.writable) return false
        const f = typeof floor === 'number' && floor >= 0 && floor === (floor | 0) ? floor : -1
        const check = validateNativeCall(opts.tileCount, f, String(type), props, true)
        if (!check.ok) {
          state.rejectedNativeTriggers.push(check.reason)
          return false
        }
        state.nativeTriggers.push({ floor: f, type: String(type), props: check.props })
        return true
      },
      emitCompile(floor: unknown, type: unknown, props?: unknown) {
        if (!state.compileOnly || state.compileRejected) return false
        if (state.emits.length >= SANDBOX_LIMITS.maxCompileEmits) {
          state.compileRejected = true
          state.compileRejectReasons.push('maxCompileEmits exceeded')
          return false
        }
        const f = typeof floor === 'number' && floor >= 0 && floor === (floor | 0) ? floor : -1
        const check = validateNativeCall(opts.tileCount, f, String(type), props, false)
        if (!check.ok) {
          state.compileRejected = true
          state.compileRejectReasons.push(check.reason)
          return false
        }
        if (String(type) === 'SetConditionalEvents') {
          if (state.conditionalFloors.has(f)) {
            state.compileRejected = true
            state.compileRejectReasons.push(`duplicate SetConditionalEvents on floor ${f}`)
            return false
          }
          state.conditionalFloors.add(f)
        }
        state.emits.push({ floor: f, type: String(type), props: check.props })
        return true
      },
    }),
    overlay: Object.freeze({
      setBox(key: unknown, rawOpts?: unknown) {
        if (!state.writable) return
        const k = String(key)
        if (!k || k.length > SANDBOX_LIMITS.maxKeyLength) return
        if (!state.boxes.has(k) && state.boxes.size >= SANDBOX_LIMITS.maxOverlayBoxes) return
        const o = (typeof rawOpts === 'object' && rawOpts !== null ? rawOpts : {}) as Record<string, unknown>
        const x = safeNum(o.x, 0.5)
        const y = safeNum(o.y, 0.5)
        const width = safeNum(o.width, 1)
        const height = safeNum(o.height, 1)
        const alpha = Math.max(0, Math.min(1, safeNum(o.alpha, 1)))
        const color = typeof o.color === 'string' && HEX_COLOR.test(o.color) ? o.color.replace(/^#/, '') : 'FFFFFF'
        const visible = alpha > 0.0005 && width > 0 && height > 0
        state.boxes.set(k, { key: k, x, y, width, height, alpha, color, visible })
      },
      clearBox(key: unknown) {
        if (!state.writable) return
        state.boxes.delete(String(key))
      },
    }),
    decoration: Object.freeze({
      projectViewport(uid: unknown) {
        const u = String(uid)
        if (!u) return null
        return { x: 0.4, y: 0.4, width: 0.2, height: 0.2, centerX: 0.5, centerY: 0.5 }
      },
      setShader(uid: unknown, bundlePath: unknown, shaderName: unknown) {
        if (!state.writable) return
        const u = String(uid), b = String(bundlePath), s = String(shaderName)
        if (!u || !b || !s) return
        if (!state.decoShaders.has(u) && state.decoShaders.size >= SANDBOX_LIMITS.maxDecoQuads) return
        if (opts.packageFiles && !opts.packageFiles.has(b.toLowerCase())) state.missingBundles.add(b)
        state.decoShaders.add(u)
      },
      clearShader(uid: unknown) {
        if (!state.writable) return
        state.decoShaders.delete(String(uid))
      },
    }),
    audio: Object.freeze({
      spectrum(bins: unknown) {
        const b = Math.trunc(safeNum(bins, 64))
        const size = b >= 512 ? 512 : b >= 256 ? 256 : b >= 128 ? 128 : 64
        const out = new Array<number>(size).fill(0)
        for (let i = 0; i < Math.min(size, opts.spectrum.length); i++) out[i] = safeNum(opts.spectrum[i], 0)
        return out
      },
    }),
    controls: Object.freeze({
      set(key: unknown, val: unknown, priority?: unknown) {
        if (!state.writable) return false
        const k = String(key)
        if (!k || k.length > SANDBOX_LIMITS.maxKeyLength) return false
        if (!state.controls.has(k) && state.controls.size >= SANDBOX_LIMITS.maxControlKeys) return false
        const norm = normalizeControlValue(k, val)
        if (!norm.valid) return false
        state.controls.set(k, { value: norm.value, priority: Math.trunc(safeNum(priority, 0)) })
        return true
      },
      get(key: unknown) {
        const entry = state.controls.get(String(key))
        return entry ? entry.value : null
      },
      clear() {
        if (!state.writable) return
        state.controls.clear()
      },
    }),
  })

  const context = createContext({ pev }, { codeGeneration: { strings: false, wasm: false } })
  const initScript = new Script(source, { filename: 'script.js' })
  initScript.runInContext(context, { timeout: 1000 })

  const hasFn = (name: string) => typeof (context as Record<string, unknown>)[name] === 'function'
  const invoke = (name: string, timeoutMs: number, ...args: unknown[]) => {
    if (!hasFn(name)) return false
    const serialized = args.map(a => JSON.stringify(a))
    const call = new Script(`${name}(${serialized.join(', ')})`)
    call.runInContext(context, { timeout: timeoutMs })
    return true
  }

  const clearHostVisuals = () => {
    state.camera = { ...IDENTITY_CAMERA }
    state.hasCamera = false
    state.boxes.clear()
    state.controls.clear()
    state.decoShaders.clear()
  }

  const visibleBoxes = () => [...state.boxes.values()].filter(b => b.visible)
  const controlsSnapshot = () => Object.fromEntries([...state.controls.entries()].map(([k, v]) => [k, v.value]))

  return { state, hasFn, invoke, clearHostVisuals, visibleBoxes, controlsSnapshot }
}

function buildInstance(event: EventDef, floor: number, overrides?: Record<string, unknown>) {
  const params: Record<string, unknown> = {}
  for (const p of event.params ?? []) {
    if (p?.name && p.default !== undefined) params[p.name] = structuredClone(p.default)
  }
  if (overrides) Object.assign(params, overrides)
  return {
    uid: 'sim-00000000000000000000000000000001',
    id: event.id,
    kind: event.kind === 'decoration' ? 'decoration' : 'action',
    floor,
    enabled: true,
    tag: typeof params.tag === 'string' ? params.tag : '',
    params,
  }
}

export function simulateScript(options: SimulateScriptOptions): SimulateScriptReport {
  const bpm = options.bpm && Number.isFinite(options.bpm) && options.bpm > 0 ? options.bpm : 120
  const tileCount = Math.max(2, Math.min(4096, Math.trunc(options.tileCount ?? 64)))
  const floor = Math.max(0, Math.min(tileCount - 1, Math.trunc(options.floor ?? Math.min(4, tileCount - 1))))
  const durationSeconds = Math.max(0.05, Math.min(30, safeNum(options.durationSeconds, 2.0)))
  const rawStep = Math.max(0.01, Math.min(1.0, safeNum(options.stepSeconds, 0.1)))
  const frameSteps = Math.min(120, Math.max(1, Math.ceil(durationSeconds / rawStep)))
  const dt = durationSeconds / frameSteps
  const spectrum = options.spectrum ?? [0.4, 0.35, 0.25, 0.2, 0.15, 0.1]
  const secPerBeat = 60 / bpm
  const instance = buildInstance(options.event, floor, options.params)
  const kind: 'action' | 'decoration' = instance.kind === 'decoration' ? 'decoration' : 'action'

  const errors: { stage: string; message: string }[] = []
  const warnings: { code: string; message: string }[] = []
  const logs: string[] = []
  const callbacksFound: string[] = []

  // Phase 1: Compile sandbox
  const compileReport = {
    ran: false,
    emitted: [] as { floor: number; type: string; props: Record<string, unknown> }[],
    rejected: false,
    rejectedReasons: [] as string[],
  }
  try {
    const compileSb = createSandboxInstance(options.scriptSource, {
      compileOnly: true, tileCount, bpm, spectrum, packageFiles: options.packageFiles, logs,
    })
    for (const cb of SCRIPT_CALLBACKS) if (compileSb.hasFn(cb.name)) callbacksFound.push(cb.name)
    if (compileSb.hasFn('onCompile')) {
      compileReport.ran = true
      compileSb.invoke('onCompile', 500, [instance])
      compileReport.rejected = compileSb.state.compileRejected
      compileReport.rejectedReasons = compileSb.state.compileRejectReasons
      if (!compileReport.rejected) compileReport.emitted = compileSb.state.emits
      else warnings.push({ code: 'COMPILE_BATCH_REJECTED', message: `onCompile 批次被拒并回滚：${compileReport.rejectedReasons.join('; ')}` })
    }
  } catch (e) {
    errors.push({ stage: 'onCompile', message: e instanceof Error ? e.message : String(e) })
  }

  // Phase 2: Play + Rewind sandbox
  const sampledFrames: SimulatedFrame[] = []
  let peakVisibleBoxes = 0
  let nativeTriggers: { floor: number; type: string; props: Record<string, unknown> }[] = []
  let rejectedNativeTriggers: string[] = []
  let finalControls: Record<string, unknown> = {}
  const rewindCheck = {
    clean: true,
    postRewindVisibleBoxes: 0,
    postRewindCamera: { ...IDENTITY_CAMERA },
    postRewindControls: {} as Record<string, unknown>,
    postRewindDecoShaders: 0,
  }

  let stage = 'init'
  try {
    const playSb = createSandboxInstance(options.scriptSource, {
      compileOnly: false, tileCount, bpm, spectrum, packageFiles: options.packageFiles, logs,
    })
    const triggerTime = floor * secPerBeat
    const angleOffset = typeof instance.params.angleOffset === 'number' && Number.isFinite(instance.params.angleOffset)
      ? instance.params.angleOffset : 0
    const effectiveTriggerTime = triggerTime + (angleOffset / 180) * secPerBeat

    playSb.state.songPosition = effectiveTriggerTime
    playSb.state.currentFloor = floor

    stage = 'onStart'
    playSb.invoke('onStart', 1000, [instance])

    if (kind === 'action') {
      stage = 'onTrigger'
      playSb.invoke('onTrigger', 500, instance, {
        floor,
        songPosition: effectiveTriggerTime,
        triggerTime: effectiveTriggerTime,
        beat: effectiveTriggerTime / secPerBeat,
        bpm,
        pitch: 1,
        isStartReplay: false,
      })
    }

    const sampleStride = Math.max(1, Math.ceil(frameSteps / 20))
    for (let i = 0; i <= frameSteps; i++) {
      const t = effectiveTriggerTime + i * dt
      const curFloor = Math.max(0, Math.min(tileCount - 1, Math.floor(t / secPerBeat)))
      playSb.state.songPosition = t
      playSb.state.currentFloor = curFloor

      stage = 'onUpdate'
      playSb.invoke('onUpdate', 500, {
        songPosition: t,
        dspTime: 10 + t,
        beat: t / secPerBeat,
        deltaTime: dt,
        unscaledDeltaTime: dt,
        floor: curFloor,
        bpm,
        pitch: 1,
        paused: false,
      })

      stage = 'onLateUpdate'
      playSb.invoke('onLateUpdate', 500, {
        songPosition: t,
        beat: t / secPerBeat,
        deltaTime: dt,
        floor: curFloor,
        bpm,
        pitch: 1,
        paused: false,
      })

      const vis = playSb.visibleBoxes()
      if (vis.length > peakVisibleBoxes) peakVisibleBoxes = vis.length

      if (i === 0 || i === frameSteps || i % sampleStride === 0) {
        sampledFrames.push({
          songPosition: Number(t.toFixed(4)),
          floor: curFloor,
          camera: { ...playSb.state.camera },
          visibleBoxCount: vis.length,
          boxes: vis.slice(0, 12),
          controls: playSb.controlsSnapshot(),
          decoShaderCount: playSb.state.decoShaders.size,
        })
      }
    }

    nativeTriggers = playSb.state.nativeTriggers
    rejectedNativeTriggers = playSb.state.rejectedNativeTriggers
    finalControls = playSb.controlsSnapshot()
    for (const reason of rejectedNativeTriggers) {
      warnings.push({ code: 'REJECTED_NATIVE_TRIGGER', message: `pev.native.trigger 被拒绝：${reason}` })
    }
    for (const bundle of playSb.state.missingBundles) {
      warnings.push({ code: 'MISSING_SHADER_BUNDLE', message: `pev.decoration.setShader 引用的包内资源束不存在：${bundle}` })
    }

    if (options.testPause !== false) {
      stage = 'onPause'
      playSb.state.paused = true
      playSb.invoke('onPause', 500, true)
      playSb.state.paused = false
      playSb.invoke('onPause', 500, false)
    }

    // Rewind + post-rewind frame check (verifies script clears internal active queues!)
    playSb.clearHostVisuals()
    playSb.state.songPosition = 0
    playSb.state.currentFloor = 0
    stage = 'onRewind'
    playSb.invoke('onRewind', 500, { floor: 0, isRestart: true, reason: 'Restart' })

    stage = 'postRewindFrame'
    playSb.invoke('onUpdate', 500, {
      songPosition: 0, dspTime: 10, beat: 0, deltaTime: dt, unscaledDeltaTime: dt,
      floor: 0, bpm, pitch: 1, paused: false,
    })
    playSb.invoke('onLateUpdate', 500, {
      songPosition: 0, beat: 0, deltaTime: dt, floor: 0, bpm, pitch: 1, paused: false,
    })

    const postBoxes = playSb.visibleBoxes()
    const postControls = playSb.controlsSnapshot()
    const postCam = { ...playSb.state.camera }
    const camDirty = postCam.dx !== 0 || postCam.dy !== 0 || postCam.rotation !== 0 || postCam.zoom !== 1
    rewindCheck.postRewindVisibleBoxes = postBoxes.length
    rewindCheck.postRewindCamera = postCam
    rewindCheck.postRewindControls = postControls
    rewindCheck.postRewindDecoShaders = playSb.state.decoShaders.size
    rewindCheck.clean = postBoxes.length === 0 && !camDirty && Object.keys(postControls).length === 0 && playSb.state.decoShaders.size === 0
    if (!rewindCheck.clean) {
      warnings.push({
        code: 'REWIND_STATE_LEAK',
        message: 'onRewind 后的下一帧仍产生了可见矩形/镜头偏移/控制覆写或着色器，请确保 onRewind 清空脚本内部状态队列。',
      })
    }

    stage = 'onDispose'
    playSb.invoke('onDispose', 500)
  } catch (e) {
    errors.push({ stage, message: e instanceof Error ? e.message : String(e) })
  }

  // Phase 3: isStartReplay check for action events
  const startReplayCheck = { ran: false, nativeTriggerFired: false }
  if (options.testStartReplay !== false && kind === 'action') {
    try {
      const replaySb = createSandboxInstance(options.scriptSource, {
        compileOnly: false, tileCount, bpm, spectrum, packageFiles: options.packageFiles, logs: [],
      })
      const triggerTime = floor * secPerBeat
      replaySb.state.songPosition = triggerTime + 0.05
      replaySb.state.currentFloor = floor
      replaySb.invoke('onStart', 1000, [instance])
      startReplayCheck.ran = replaySb.invoke('onTrigger', 500, instance, {
        floor,
        songPosition: triggerTime + 0.05,
        triggerTime,
        beat: (triggerTime + 0.05) / secPerBeat,
        bpm,
        pitch: 1,
        isStartReplay: true,
      })
      startReplayCheck.nativeTriggerFired = replaySb.state.nativeTriggers.length > 0
      if (startReplayCheck.nativeTriggerFired) {
        warnings.push({
          code: 'START_REPLAY_NATIVE_TRIGGER',
          message: 'ctx.isStartReplay 为 true 时调用了 pev.native.trigger，检查点/中途开局会错误补发一次性原版闪光或特效。',
        })
      }
      replaySb.invoke('onDispose', 500)
    } catch (e) {
      errors.push({ stage: 'startReplay', message: e instanceof Error ? e.message : String(e) })
    }
  }

  // Phase 4: Editor preview sandbox
  const editorPreview = { ran: false, visibleBoxCount: 0, camera: { ...IDENTITY_CAMERA } }
  if (options.testEditorPreview !== false) {
    try {
      const previewSb = createSandboxInstance(options.scriptSource, {
        compileOnly: false, tileCount, bpm, spectrum, packageFiles: options.packageFiles, logs: [],
      })
      previewSb.state.started = false
      if (previewSb.hasFn('onEditorPreview')) {
        editorPreview.ran = true
        previewSb.invoke('onEditorPreview', 500, [instance], 0.016)
        previewSb.invoke('onEditorPreview', 500, [instance], 0.016)
        editorPreview.visibleBoxCount = previewSb.visibleBoxes().length
        editorPreview.camera = { ...previewSb.state.camera }
      }
      previewSb.invoke('onDispose', 500)
    } catch (e) {
      errors.push({ stage: 'onEditorPreview', message: e instanceof Error ? e.message : String(e) })
    }
  }

  return {
    ok: errors.length === 0,
    eventId: instance.id,
    kind,
    callbacksFound,
    errors,
    warnings,
    compile: compileReport,
    play: {
      frameCount: frameSteps + 1,
      peakVisibleBoxes,
      nativeTriggers,
      rejectedNativeTriggers,
      finalControls,
      sampledFrames,
    },
    rewindCheck,
    startReplayCheck,
    editorPreview,
    logs,
  }
}
