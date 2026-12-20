import assert from 'node:assert/strict'
import test from 'node:test'
import { Script } from 'node:vm'
import { blueprint, catalog, compileGraph, graphDiagnostics, simulateGraph } from '../shared/graph.js'
import type { EventDef, Graph, GraphNode } from '../shared/model.js'

const neutral = { x: 0, y: 0, rotation: 0, zoom: 1 }
type Frame = ReturnType<typeof simulateGraph>
type Trigger = { songPosition: number; triggerTime?: number; bpm?: number; isStartReplay?: boolean }
type Instance = { uid: string; params?: Record<string, unknown>; id?: string; enabled?: boolean }

function host(graph: Graph, event: EventDef, spectrum: number[] = []) {
  let overlayWrites = 0
  let camera = neutral, samples = 0, clears = 0
  const boxes = new Map<string, Frame['boxes'][number]>()
  const pev = {
    camera: {
      setDelta(x: number, y: number, rotation: number, zoom: number) { camera = { x, y, rotation, zoom } },
      clearDelta() { camera = neutral; clears++ },
    },
    overlay: {
      setBox(key: string, box: Frame['boxes'][number]) { overlayWrites++; boxes.set(key, { ...box }) },
      clearBox(key: string) { boxes.delete(key) },
    },
    audio: { spectrum(bins: number) { assert.equal(bins, 64); samples++; return spectrum } },
  }
  const script = new Script(compileGraph(graph, event))
  const runtime = { pev } as {
    pev: typeof pev
    onStart(items: Instance[]): void
    onTrigger(item: Instance, ctx: Trigger): void
    onUpdate(ctx: { songPosition: number; bpm: number }): void
    onDispose(): void
    onRewind(): void
  }
  script.runInNewContext(runtime)
  runtime.onStart([])
  return {
    runtime, boxes, startupWrites: overlayWrites, get samples() { return samples }, get clears() { return clears },
    frame() { return { camera, boxes: [...boxes.values()] } },
    update(songPosition: number, bpm = 120) {
      runtime.onUpdate({ songPosition, bpm })
      return this.frame()
    },
  }
}

function node(id: string, type: string, inputs: GraphNode['inputs'] = {}): GraphNode {
  return { id, type, inputs, x: 0, y: 0 }
}

test('editable blueprints have room for every socket and match their PEV scripts', () => {
  const spectrum = [0.25, 0.08, 0.18, 0, 0.04]
  for (const name of ['pulse', 'shake', 'spectrum', 'blank'] as const) {
    const { graph, event } = blueprint(name, 'studio.' + name)
    assert.deepEqual(graphDiagnostics(graph, event), [])
    const height = (n: GraphNode) => 60 + 26 * Object.keys(catalog[n.type].inputs).length
    for (const [i, n] of graph.nodes.entries()) {
      for (const m of graph.nodes.slice(i + 1)) {
        assert.ok(Math.abs(n.x - m.x) >= 190 || n.y + height(n) <= m.y || m.y + height(m) <= n.y,
          name + ': ' + n.id + ' overlaps ' + m.id)
      }
    }
    const h = host(graph, event, spectrum)
    const params = { color: '#45A1CA', cycles: 2, size: 0.12, duration: 2, speed: 3, gain: 2 }
    h.runtime.onTrigger({ uid: 'a', params }, { songPosition: 0 })
    for (const seconds of [0, 0.0625, 0.25, 1.875, 2]) {
      const frame = h.update(seconds)
      assert.deepEqual(frame, simulateGraph(graph, event, { seconds, bpm: 120, params, spectrum }), name)
      if (seconds !== 0.25) continue
      if (name === 'pulse') {
        assert.equal(frame.boxes[0].color, '45A1CA')
        assert.ok(frame.boxes.some(b => b.width > params.size && b.alpha > 0))
      } else if (name === 'shake') assert.notEqual(frame.camera.x, 0)
      else if (name === 'spectrum') assert.equal(frame.boxes[1].height, 0.16)
      else assert.deepEqual(frame, { camera: neutral, boxes: [] })
    }
    assert.equal(h.samples, name === 'spectrum' ? 4 : 0)
  }
})

test('custom graph resolves forward links, preserves layer order and converts beats at trigger BPM', () => {
  const name = 'angle "特殊"'
  const event: EventDef = { id: 'demo', kind: 'action', params: [
    { name: 'duration', type: 'Float', default: 4, unit: 'beats' },
    { name, type: 'Float', default: Math.PI / 2 },
  ] }
  const graph = { nodes: [
    node('front', 'overlay', { color: { node: 'ink' }, width: { node: 'sine' }, alpha: 2 }),
    node('second', 'overlay', { width: -1, alpha: -0.5 }),
    node('move', 'camera', { x: { node: 'sum' }, y: { node: 'length' }, rotation: { node: 'tempo' }, zoom: 2 }),
    node('lean', 'camera', { x: { node: 'sine' }, zoom: 0.75 }),
    node('sum', 'sum', { b: { node: 'offset' }, a: { node: 'elapsed' } }),
    node('elapsed', 'time'), node('length', 'duration'), node('tempo', 'bpm'),
    node('offset', 'constant', { value: 2 }), node('ink', 'color', { value: '#446688' }),
    node('sine', 'sin', { value: { node: 'a.b' } }), node('a.b', 'param', { name }),
  ] }
  const h = host(graph, event)
  h.runtime.onTrigger({ uid: 'a' }, { songPosition: 1, bpm: 120 })
  const frame = h.update(1.5)
  assert.deepEqual(frame, simulateGraph(graph, event, { seconds: 0.5, bpm: 120 }))
  assert.deepEqual(frame.camera, { x: 3.5, y: 2, rotation: 120, zoom: 1.5 })
  assert.deepEqual(frame.boxes.map(b => [b.color, b.width, b.alpha]), [['446688', 1, 1], ['C96A40', 0, 0]])
  assert.equal(h.update(2.5, 240).camera.rotation, 240)
  assert.deepEqual(h.update(3), { camera: neutral, boxes: [] })
})

test('start replay, RepeatEvents, rewind and disposal keep separate overlay lifetimes and one camera', () => {
  const { graph, event } = blueprint('pulse', 'demo')
  graph.nodes.push(node('move', 'camera', { x: { node: 'progress' }, y: 1, rotation: -2, zoom: 1.5 }))
  const h = host(graph, event)
  const item = { uid: 'same', params: { duration: 2 } }
  const empty = { camera: neutral, boxes: [] }
  h.runtime.onStart([item])
  assert.deepEqual(h.update(0), empty)
  const replay = { songPosition: 1, triggerTime: 0, isStartReplay: true }
  h.runtime.onTrigger({ uid: 'expired', params: { duration: 0.5 } }, replay)
  h.runtime.onTrigger(item, replay)
  const first = h.update(1)
  assert.deepEqual(first, simulateGraph(graph, event, { seconds: 1, bpm: 120, params: item.params }))
  const keys = new Set(h.boxes.keys())
  h.runtime.onTrigger(item, { songPosition: 1, triggerTime: 1 })
  const both = h.update(1.5)
  assert.equal(both.boxes.length, first.boxes.length * 2)
  assert.deepEqual(both.camera, { x: 1, y: 2, rotation: -4, zoom: 2.25 })
  assert.deepEqual(h.update(2), first)
  for (const key of h.boxes.keys()) assert.ok(!keys.has(key))
  h.runtime.onRewind()
  assert.deepEqual(h.frame(), empty)
  assert.deepEqual(h.update(2.5), empty)
  h.runtime.onTrigger(item, replay)
  assert.deepEqual(h.update(1), first)
  h.runtime.onDispose()
  assert.deepEqual(h.frame(), empty)
  assert.equal(h.clears, 2)
})

test('invalid drafts report cycles, broken references, bad sockets and semantic type errors', () => {
  const event: EventDef = { id: 'demo', kind: 'action', params: [
    { name: 'ink', type: 'Color' }, { name: 'title', type: 'String' },
  ] }
  const graph = { nodes: [
    node('a', 'sum', { a: { node: 'b' } }), node('b', 'sin', { value: { node: 'a' } }),
    node('tint', 'param', { name: 'ink' }), node('unsupported', 'param', { name: 'title' }),
    node('missing', 'param', { name: 'removed' }), node('n', 'constant'),
    node('cam', 'camera', { rotation: { node: 'tint' }, x: { node: 'gone' }, zoom: NaN }),
    node('box', 'overlay', { color: { node: 'n' }, alpha: { node: 'cam' }, extra: 1 }),
    node('bad', 'color', { value: 'orange' }), node('a', 'time'), node('x', 'constructor'),
  ] }
  const problems = graphDiagnostics(graph, event)
  for (const code of ['cycle', 'param', 'reference', 'literal', 'input', 'id', 'node']) {
    assert.ok(problems.some(d => d.severity === 'error' && d.code === 'graph.' + code), code)
  }
  for (const key of ['rotation', 'color', 'alpha']) {
    assert.ok(problems.some(d => d.code === 'graph.type' && d.path.endsWith(key)), key)
  }
  assert.throws(() => compileGraph(graph, event), /循环/)
  assert.deepEqual(simulateGraph(graph, event, { seconds: 0, bpm: 120 }), { camera: neutral, boxes: [] })
})

test('imported decorations without params start once and sample audio once per frame', () => {
  const event = { id: 'demo', kind: 'decoration' } as EventDef
  const graph = { nodes: [node('bin', 'fft', { bin: 1 }), node('meter', 'overlay', { height: { node: 'bin' } })] }
  const h = host(graph, event, [0, 0.25])
  h.runtime.onStart([{ uid: 'a' }, { uid: 'b' }, { uid: 'c', enabled: false }, { uid: 'd', id: 'other' }])
  assert.deepEqual(h.update(0).boxes.map(b => b.height), [0.25, 0.25])
  assert.equal(h.samples, 1)
  h.runtime.onStart([])
  assert.deepEqual(h.update(1).boxes, [])
  assert.equal(h.samples, 1)
})

test('only overlay graphs initialize the host bridge on start and retain no warmup box', () => {
  for (const name of ['pulse', 'spectrum', 'shake', 'blank'] as const) {
    const { graph, event } = blueprint(name, 'demo.' + name)
    const h = host(graph, event)
    assert.equal(h.startupWrites, name === 'pulse' || name === 'spectrum' ? 1 : 0)
    assert.equal(h.boxes.size, 0)
  }
})
