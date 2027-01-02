import assert from 'node:assert/strict'
import { mkdir, mkdtemp, readFile, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { test } from 'node:test'
import { runInNewContext } from 'node:vm'
import { pack, unpack } from '../server/packages.js'
import { eventsOf } from '../shared/model.js'
import { showcase } from '../shared/showcase.js'
import { validate } from '../shared/validate.js'
import { withHostEnumFixture, writeHostEnumFixture } from './host-enums-fixture.js'

const id = 'demo.节奏条'

test('showcase is a fresh, editable hybrid with localized controls for every parameter type', async t => {
  const root = await mkdtemp(join(tmpdir(), 'pev-enum-showcase-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  const hostEnumsPath = await writeHostEnumFixture(root)
  const p = showcase(id)
  assert.deepEqual(validate(p, { hostEnumsPath }).map(d => [d.severity, d.code, d.path]), [['warning', 'file.missing', '/runtime/assembly']])
  const [event] = eventsOf(p)
  assert.equal(eventsOf(p).length, 1)
  assert.equal(event.id, id)
  assert.equal(event.kind, 'action')
  assert.equal(p.manifest.runtime.tier, 'hybrid')
  assert.deepEqual(new Set(event.params.map(x => x.type)), new Set([
    'Float', 'Int', 'Rating', 'Bool', 'String', 'LongString', 'File', 'Color', 'Vector2', 'FloatPair',
    'Tile', 'Enum:Ease', 'Choice', 'Note',
  ]))
  const labels = [p.manifest.name, event.name]
  for (const item of [...event.groups, ...p.manifest.settings]) labels.push(item.label)
  for (const param of event.params) {
    assert.ok(event.groups.some((g: { name: string }) => g.name === param.group))
    labels.push(param.label)
    if (param.type === 'Note') labels.push(param.text)
    for (const option of param.options ?? []) labels.push(option.label)
  }
  for (const value of labels) assert.ok(value.en && value['zh-CN'])
  assert.ok(event.params.some(p => p.showIf) && event.params.some(p => p.hideIf))
  for (const s of p.manifest.settings) assert.equal(s.default, false)
  event.params.find(p => p.name === 'mode')!.options[0].label.en = 'Edited'
  assert.notDeepEqual(p, showcase(id))
  assert.notEqual(p.manifest.runtime.assembly, showcase('demo.other').manifest.runtime.assembly)
})

test('local net48 build produces a complete .event and preserves editable JS and C#', {
  skip: !process.env.ADOFAI_GAME_DIR && 'requires ADOFAI_GAME_DIR and net48 tooling',
}, async t => {
  const root = await mkdtemp(join(tmpdir(), 'pev-showcase-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  const assets = join(root, 'assets'), output = join(root, 'showcase.event'), dest = join(root, 'unpacked')
  await withHostEnumFixture(async hostEnumsPath => {
    await mkdir(assets)
    const p = showcase(id)
    const built = await pack(p, assets, output, true)
    assert.match(built.sha256!, /^[0-9A-F]{64}$/)
    const saved = await unpack(await readFile(output), dest)
    assert.deepEqual(saved.manifest, p.manifest)
    assert.deepEqual(saved.sources, p.sources)
    assert.deepEqual(saved.assets, [p.manifest.runtime.assembly])
    assert.equal((await readFile(join(dest, saved.assets[0]))).toString('ascii', 0, 2), 'MZ')
    assert.deepEqual(validate(saved, { hostEnumsPath }), [])
  })
})

type Box = { x: number; y: number; width: number; height: number; alpha: number; color: string }
type Props = Record<string, unknown>
function instance(params: Props = {}) {
  const [event] = eventsOf(showcase(id))
  const defaults = Object.fromEntries(event.params.map(p => [p.name, p.default]))
  return { uid: 'a', id, floor: 3, kind: 'action', enabled: true, params: { ...defaults, ...params } }
}

function host() {
  const project = showcase(id)
  const boxes = new Map<string, Box>(), shaders = new Map<string, string>()
  const controls = new Map<string, number>(), logs: string[] = []
  const calls: { kind: string; floor: number; type: string; props: Props }[] = []
  const camera: number[] = [], spectrum = Array(64).fill(0)
  const clock = { started: false, songPosition: 0 }
  const pev = {
    log: (s: string) => logs.push(s), clock: () => clock,
    chart: {
      info: () => ({ baseBpm: 120, tileCount: 8 }),
      resolveTargetFloor: (src: number, rel: string, off: number) => (rel === 'Start' ? 0 : rel === 'End' ? 7 : src) + off,
      getTile: (f: number) => f >= 0 && f < 8 ? { floor: f } : null,
      beatsToSeconds: (b: number, f: number) => b * (f === 7 ? 1 : 0.5),
      secondsToBeats: (s: number, f: number) => s * (f === 7 ? 1 : 2),
      floorToSeconds: (f: number) => f / 2,
    },
    native: {
      emitCompile(floor: number, type: string, props: Props) { calls.push({ kind: 'compile', floor, type, props }); return true },
      trigger(type: string, floor: number, props: Props) { calls.push({ kind: 'live', floor, type, props }); return true },
    },
    audio: { spectrum(bins: number) { assert.equal(bins, 64); return spectrum } },
    camera: {
      setDelta(_x: number, _y: number, rotation: number) { camera[0] = rotation },
      clearDelta() { camera.length = 0 },
    },
    controls: {
      set(key: string, value: number) { controls.set(key, value); return true },
      get: (key: string) => controls.get(key), clear: () => controls.clear(),
    },
    overlay: { setBox: (key: string, box: Box) => boxes.set(key, box), clearBox: (key: string) => boxes.delete(key) },
    decoration: {
      projectViewport: (uid: string) => uid === 'target' ? { centerX: 0.2, centerY: 0.6 } : null,
      setShader(uid: string, path: string, name: string) { shaders.set(uid, path + ':' + name) },
      clearShader: (uid: string) => shaders.delete(uid),
    },
  }
  const api: Record<string, (...args: any[]) => void> = {}
  runInNewContext(project.sources[project.manifest.runtime.script], Object.assign(api, { pev }))
  function trigger(item: ReturnType<typeof instance>, triggerTime = 0, songPosition = triggerTime, isStartReplay = false) {
    api.onTrigger(item, { triggerTime, songPosition, floor: item.floor, isStartReplay })
  }
  function frame(songPosition: number) {
    api.onUpdate({ songPosition, paused: false })
    api.onLateUpdate({ songPosition, paused: false })
    return [...boxes.values()]
  }
  return { api, trigger, frame, boxes, controls, camera, shaders, calls, logs, clock, spectrum }
}

test('defaults animate only bars; pause, overlap, replay from time zero and expiration use song time', () => {
  const h = host(), item = instance()
  h.api.onCompile([item])
  h.api.onStart([item])
  h.trigger(item, 0, 0.5, true)
  const first = h.frame(0.5)
  assert.equal(first.length, 9)
  assert.ok(first.every(b => b.height > 0 && b.alpha > 0 && b.alpha <= 1 && b.color === '42D9BE'))
  h.api.onPause(true)
  assert.deepEqual(h.frame(10), first)
  h.api.onPause(false)
  assert.notDeepEqual(h.frame(0.75), first)
  h.trigger(item, 1)
  assert.equal(h.frame(1.5).length, 18)
  assert.equal(h.frame(2).length, 9)
  assert.equal(h.frame(3).length, 0)
  h.trigger(item, 0, 12, true)
  assert.equal(h.frame(12).length, 0)
  assert.equal(h.controls.size + h.shaders.size + h.camera.length + h.calls.length + h.logs.length, 0)
})

test('FFT, reference tempo and shared camera, control and shader resources follow active triggers', () => {
  const h = host()
  const item = instance({ count: 1, camera: 'Override', targetUid: 'target', shader: true, bundle: 'art.bundle',
    shaderName: 'Glow', mode: 'Spectrum', reference: [0, 'End'], color: '#F0402080' })
  h.trigger(item)
  h.trigger(instance({ camera: 'Add', count: 1, duration: 1 }))
  const [quiet] = h.frame(0.1)
  assert.equal(quiet.x, 0.2)
  assert.equal(quiet.y, 0.6)
  assert.equal(quiet.color, 'F04020')
  assert.ok(Math.abs(h.camera[0]) > 0)
  h.spectrum[0] = 0.5
  const [loud] = h.frame(0.75)
  assert.ok(loud.height > quiet.height && loud.alpha > 0 && loud.alpha < 0.5)
  assert.equal(h.camera.length, 0)
  h.trigger(item, 1)
  assert.equal(h.frame(3).length, 2)
  assert.equal(h.frame(4).length, 1)
  assert.equal(h.controls.get('camera.zoom'), 1.015)
  assert.equal(h.shaders.get('target'), 'art.bundle:Glow')
  assert.equal(h.frame(5).length + h.shaders.size + h.controls.size, 0)
  for (let i = 0; i < 6; i++) h.trigger(instance({ count: 12, camera: 'Add' }))
  assert.equal(h.frame(0.2).length, 48)
  h.api.onRewind({ floor: 0, isRestart: true })
  assert.equal(h.boxes.size + h.camera.length, 0)
  assert.equal(h.frame(0.25).length, 0)
  h.trigger(item)
  h.frame(0.25)
  h.api.onDispose()
  assert.equal(h.boxes.size + h.shaders.size + h.controls.size, 0)
})

test('compile and live flash are exclusive, skip disabled rows and do not replay a one-shot', () => {
  const h = host(), compiled = instance({ flash: 'Compile', angleOffset: 90 }), live = instance({ flash: 'Live' })
  h.api.onCompile([compiled, live, { ...compiled, enabled: false }])
  h.trigger(compiled)
  h.trigger(live, 0, 0.3, true)
  h.trigger(live, 0.5)
  assert.deepEqual(h.calls.map(c => [c.kind, c.type, c.floor]), [['compile', 'Flash', 3], ['live', 'Flash', 3]])
  assert.equal(h.calls[0].props.angleOffset, 90)
  assert.equal(h.calls[1].props.ease, 'OutQuad')
  assert.ok(!Object.hasOwn(h.calls[1].props, 'angleOffset'))
})

test('editor preview draws one row, responds to edits and never activates game-only effects', () => {
  const h = host()
  const item = instance({ count: 5, mode: 'Spectrum', camera: 'Override', flash: 'Live',
    targetUid: 'target', shader: true, bundle: 'art.bundle', shaderName: 'Glow' })
  h.api.onEditorPreview([instance({ preview: false }), item, instance()], 0.5)
  assert.equal(h.boxes.size, 5)
  h.clock.started = true
  h.clock.songPosition = 1.75 // Floor 3 starts at 1.5s; 90 degrees here adds 0.25s.
  const row = instance({ count: 1, camera: 'Add', angleOffset: 90, reference: [0, 'End'] })
  h.api.onEditorPreview([row], 0.1)
  assert.equal(h.boxes.size, 1)
  assert.equal([...h.boxes.values()][0].alpha, 0)
  h.clock.songPosition += 2
  h.api.onEditorPreview([row], 0.1)
  assert.ok([...h.boxes.values()][0].alpha > 0) // Two seconds is half of this four-beat loop.
  h.api.onEditorPreview([], 0.1)
  assert.equal(h.boxes.size + h.controls.size + h.shaders.size + h.calls.length + h.camera.length, 0)
})
