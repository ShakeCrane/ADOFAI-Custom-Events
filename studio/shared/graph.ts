import type { Diagnostic, EventDef, Graph, GraphNode, Param, Template } from './model.js'

type Socket = 'number' | 'color' | 'effect'
type Spec = { label: string; category: string; inputs: Record<string, number | string>; output: Socket }
function spec(label: string, category: string, inputs: Spec['inputs'] = {}, output: Socket = 'number'): Spec {
  return { label, category, inputs, output }
}

export const catalog: Record<string, Spec> = {
  param: spec('事件参数', '输入', { name: '' }), // Actual output follows the selected parameter.
  constant: spec('数值', '输入', { value: 1 }),
  color: spec('颜色', '输入', { value: 'C96A40' }, 'color'),
  time: spec('已过秒数', '时间'),
  duration: spec('持续秒数', '时间'),
  progress: spec('进度', '时间'),
  bpm: spec('每分钟拍数', '时间'),
  fft: spec('频谱采样', '音频', { bin: 0, gain: 1 }),
  sum: spec('相加', '运算', { a: 0, b: 0 }),
  multiply: spec('相乘', '运算', { a: 1, b: 1 }),
  scale: spec('缩放与偏移', '运算', { value: 0, scale: 1, offset: 0 }),
  clamp: spec('限制范围', '运算', { value: 0, min: 0, max: 1 }),
  sin: spec('正弦（弧度）', '运算', { value: 0 }),
  wave: spec('正弦波（周期）', '动画', { time: 0, cycles: 1, phase: 0 }),
  envelope: spec('淡入淡出', '动画', { progress: 0, attack: 0.1, release: 0.3 }),
  camera: spec('镜头偏移', '输出', { x: 0, y: 0, rotation: 0, zoom: 1 }, 'effect'),
  overlay: spec('叠加矩形', '输出', {
    x: 0.5, y: 0.5, width: 0.2, height: 0.2, alpha: 1, color: 'C96A40',
  }, 'effect'),
}

function paramType(param?: Param): Socket | undefined {
  switch (param?.type) {
    case 'Int': case 'Float': case 'Rating': return 'number'
    case 'Color': return 'color'
  }
}

const hex = /^#?(?:[a-f\d]{6}|[a-f\d]{8})$/i
function isColor(value: unknown): value is string {
  return typeof value === 'string' && hex.test(value)
}

// Validate all components, even while the user is editing an unconnected branch.
function plan(graph: Graph, event: EventDef) {
  const diagnostics: Diagnostic[] = []
  const params = new Map((Array.isArray(event.params) ? event.params : []).map(p => [p?.name, p]))
  const nodes = new Map<string, GraphNode>()
  const outputs = new Map<string, Socket>()
  const dependents = new Map<string, GraphNode[]>()
  const pending = new Map<GraphNode, number>()
  const order: GraphNode[] = []
  const effects: GraphNode[] = []
  function error(code: string, path: string, message: string) {
    diagnostics.push({ severity: 'error', code: 'graph.' + code, path: 'graphs.' + event.id + '.nodes' + path, message })
  }
  const list = Array.isArray(graph?.nodes) ? graph.nodes : []
  if (list !== graph?.nodes) error('nodes', '', '节点列表必须是数组')
  if (params.has('duration') && paramType(params.get('duration')) !== 'number') {
    error('duration', '', '持续时间参数 duration 必须是数值')
  }
  for (const [i, n] of list.entries()) {
    const path = '[' + i + ']'
    if (typeof n?.id !== 'string' || !n.id.trim() || nodes.has(n.id)) {
      error('id', path + '.id', '节点 ID 为空或重复：' + n?.id)
      continue
    }
    if (typeof n.type !== 'string' || !Object.hasOwn(catalog, n.type) ||
        !n.inputs || typeof n.inputs !== 'object' || Array.isArray(n.inputs)) {
      error('node', path, '未知节点类型或输入格式无效：' + n.type)
      continue
    }
    nodes.set(n.id, n)
    dependents.set(n.id, [])
    if (n.type === 'param') {
      const name = n.inputs.name
      const param = typeof name === 'string' && params.get(name)
      const type = param && paramType(param)
      if (type) outputs.set(n.id, type)
      else error('param', path + '.inputs.name', param ? '需要数值或颜色参数：' + name : '请选择已有参数：' + name)
    } else {
      outputs.set(n.id, catalog[n.type].output)
    }
  }
  for (const [i, n] of list.entries()) {
    if (!n || nodes.get(n.id) !== n) continue
    let count = 0
    const defaults = catalog[n.type].inputs
    for (const [key, value] of Object.entries(n.inputs)) {
      const path = '[' + i + '].inputs.' + key
      if (!Object.hasOwn(defaults, key)) {
        error('input', path, '未知输入：' + key)
        continue
      }
      if (n.type === 'param') continue
      const expected = typeof defaults[key] === 'number' ? 'number' : 'color'
      if (value && typeof value === 'object') {
        const users = dependents.get(value.node)
        if (!users) error('reference', path, '连线引用了不存在的节点：' + value.node)
        else {
          users.push(n)
          count++
          if (outputs.has(value.node) && outputs.get(value.node) !== expected) {
            error('type', path, '连线类型不匹配：' + key + (expected === 'number' ? ' 需要数值' : ' 需要颜色'))
          }
        }
      } else if (expected === 'number' ? !Number.isFinite(value) : !isColor(value)) {
        error('literal', path, expected === 'number' ? '请输入有限数值' : '请输入六位或八位十六进制颜色')
      }
    }
    if (outputs.get(n.id) === 'effect') effects.push(n)
    if (count) pending.set(n, count)
    else order.push(n)
  }
  // Kahn's algorithm avoids recursion on deep graphs. Emit sinks in layer order below.
  for (const node of order) {
    for (const user of dependents.get(node.id)!) {
      const count = pending.get(user)! - 1
      pending.set(user, count)
      if (!count) order.push(user)
    }
  }
  if (order.length < nodes.size) error('cycle', '', '图中存在循环连线')
  if (effects.filter(n => n.type === 'overlay').length > 64) error('boxes', '', 'PEV 每个脚本最多支持 64 个叠加矩形')
  return { diagnostics, params, order: order.filter(n => outputs.get(n.id) !== 'effect'), effects }
}

export function graphDiagnostics(graph: Graph, event: EventDef): Diagnostic[] {
  return plan(graph, event).diagnostics
}

type Context = { seconds: number; bpm: number; params?: Record<string, any>; spectrum?: number[] }
type Box = { x: number; y: number; width: number; height: number; alpha: number; color: string }
type Frame = { camera: { x: number; y: number; rotation: number; zoom: number }; boxes: Box[] }

function finite(value: unknown, fallback = 0) {
  return value != null && Number.isFinite(Number(value)) ? Number(value) : fallback
}
function defaultValue(p: Param) {
  if (paramType(p) === 'color') return isColor(p.default) ? p.default.replace(/^#/, '') : 'FFFFFF'
  return finite(p.default, p.name === 'duration' ? 4 : 0)
}

// Socket order comes from the catalog, never the order in an imported JSON object.
function inputs<T>(node: GraphNode, registers: Map<string, T>, literal: (v: number | string) => T) {
  return Object.entries(catalog[node.type].inputs).map(([name, def]) => {
    const value = node.inputs[name] ?? def
    return typeof value === 'object' ? registers.get(value.node)! : literal(value)
  })
}

/** Preview one trigger. Time is local; a duration in beats uses the trigger BPM. */
export function simulateGraph(graph: Graph, event: EventDef, ctx: Context): Frame {
  const frame: Frame = { camera: { x: 0, y: 0, rotation: 0, zoom: 1 }, boxes: [] }
  const { diagnostics, params, order, effects } = plan(graph, event)
  if (diagnostics.length) return frame
  const bpm = ctx.bpm > 0 && Number.isFinite(ctx.bpm) ? ctx.bpm : 120
  const length = params.get('duration')
  const seconds = ctx.seconds
  const duration = finite(ctx.params?.duration, length ? Number(defaultValue(length)) : 4)
    * (length?.unit === 'beats' ? 60 / bpm : 1)
  if (!(seconds >= 0 && seconds < duration)) return frame
  const values = new Map<string, number | string>()
  const read = (node: GraphNode) => inputs(node, values, v => v)
  for (const node of order) {
    if (node.type === 'param') {
      const p = params.get(String(node.inputs.name))!
      const value = ctx.params?.[p.name]
      const fallback = defaultValue(p)
      values.set(node.id, typeof fallback === 'number' ? finite(value, fallback)
        : isColor(value) ? value.replace(/^#/, '') : fallback)
      continue
    }
    if (node.type === 'color') {
      values.set(node.id, String(read(node)[0]).replace(/^#/, ''))
      continue
    }
    const [a, b, c] = read(node) as number[]
    let value: number
    switch (node.type) {
      case 'constant': value = a; break
      case 'time': value = seconds; break
      case 'duration': value = duration; break
      case 'progress': value = seconds / duration; break
      case 'bpm': value = bpm; break
      case 'fft': value = finite(ctx.spectrum?.[Math.floor(a)]) * b; break
      case 'sum': value = a + b; break
      case 'multiply': value = a * b; break
      case 'scale': value = a * b + c; break
      case 'clamp': value = Math.max(b, Math.min(c, a)); break
      case 'sin': value = Math.sin(a); break
      case 'wave': value = Math.sin((a * b + c) * 2 * Math.PI); break
      case 'envelope': value = Math.max(0, Math.min(1, b > 0 ? a / b : 1, c > 0 ? (1 - a) / c : 1)); break
      default: throw Error('未知运算：' + node.type)
    }
    values.set(node.id, finite(value))
  }
  const cam = frame.camera
  for (const node of effects) {
    const [x, y, a, b, alpha, color] = read(node) as [number, number, number, number, number, string]
    if (node.type === 'camera') {
      cam.x += x
      cam.y += y
      cam.rotation += a
      cam.zoom *= b
    } else {
      frame.boxes.push({ x, y, width: Math.max(0, a), height: Math.max(0, b),
        alpha: Math.max(0, Math.min(1, alpha)), color: color.replace(/^#/, '') })
    }
  }
  if (!(cam.zoom > 0.05 && cam.zoom < 20)) cam.zoom = 1
  return frame
}

// Emit straight-line code: register names are internal and all user literals are JSON.
export function compileGraph(graph: Graph, event: EventDef): string {
  const { diagnostics, params, order, effects } = plan(graph, event)
  if (diagnostics.length) throw Error(diagnostics.map(d => d.path + ': ' + d.message).join('\n'))
  const vars = new Map<string, string>()
  const read = (node: GraphNode) => inputs(node, vars, v => JSON.stringify(v))
  const lines: string[] = []
  for (const node of order) {
    const [a, b, c] = read(node)
    let expr: string
    switch (node.type) {
      case 'param': {
        const fallback = defaultValue(params.get(String(node.inputs.name))!)
        const fn = typeof fallback === 'number' ? 'num' : 'color'
        expr = `${fn}(p[${a}], ${JSON.stringify(fallback)})`
        break
      }
      case 'constant': case 'color': expr = a; break
      case 'time': expr = 'seconds'; break
      case 'duration': expr = 't.duration'; break
      case 'progress': expr = 'seconds / t.duration'; break
      case 'bpm': expr = 'bpm'; break
      case 'fft': expr = `num(spectrum[Math.floor(${a})], 0) * ${b}`; break
      case 'sum': expr = `${a} + ${b}`; break
      case 'multiply': expr = `${a} * ${b}`; break
      case 'scale': expr = `${a} * ${b} + ${c}`; break
      case 'clamp': expr = `Math.max(${b}, Math.min(${c}, ${a}))`; break
      case 'sin': expr = `Math.sin(${a})`; break
      case 'wave': expr = `Math.sin((${a} * ${b} + ${c}) * 2 * Math.PI)`; break
      case 'envelope': expr = `fade(${a}, ${b}, ${c})`; break
      default: throw Error('未知运算：' + node.type)
    }
    const id = 'v' + vars.size
    vars.set(node.id, id)
    const scalar = node.type !== 'color' && node.type !== 'param'
    lines.push(`var ${id} = ${scalar ? 'num(' + expr + ', 0)' : expr};`)
  }
  let boxes = 0
  for (const node of effects) {
    const [x, y, a, b, alpha, color] = read(node)
    if (node.type === 'camera') {
      lines.push(`dx += ${x}; dy += ${y}; rot += ${a}; zoom *= ${b}; camera = true;`)
    } else {
      lines.push(`pev.overlay.setBox(t.key + ${boxes++}, { x: ${x}, y: ${y}, width: Math.max(0, ${a}), height: Math.max(0, ${b}), alpha: Math.max(0, Math.min(1, ${alpha})), color: ${color}.replace(/^#/, "") });`)
    }
  }
  const length = params.get('duration')
  const duration = length ? defaultValue(length) : 4
  const fft = order.some(n => n.type === 'fft')
  return `// PEV 2.1 — Studio
var active = [], serial = 0, hasCamera = false;
function num(value, fallback) {
  return value != null && isFinite(Number(value)) ? Number(value) : fallback;
}
function color(value, fallback) {
  return typeof value === "string" && ${hex}.test(value) ? value.replace(/^#/, "") : fallback;
}
function fade(t, attack, release) {
  return Math.max(0, Math.min(1, attack > 0 ? t / attack : 1, release > 0 ? (1 - t) / release : 1));
}
function clearBoxes(t) {
  if (t.shown) for (var i = 0; i < ${boxes}; i++) pev.overlay.clearBox(t.key + i);
  t.shown = false;
}
function onRewind() {
  for (var i = 0; i < active.length; i++) clearBoxes(active[i]);
  active = [];
  if (hasCamera) pev.camera.clearDelta();
  hasCamera = false;
}
function onDispose() { onRewind(); }
function onStart(instances) {
  onRewind();${boxes ? `
  // Resolve the Jint/Unity overlay bridge during startup, before the 25 ms frame budget.
  pev.overlay.setBox("warm", { width: 0, height: 0, alpha: 0 });
  pev.overlay.clearBox("warm");` : ''}${event.kind === 'decoration' ? `
  // Decorations do not receive scheduled action triggers.
  for (var i = 0; instances && i < instances.length; i++) {
    onTrigger(instances[i], { songPosition: 0, triggerTime: 0 });
  }` : ''}
}
function onTrigger(inst, ctx) {
  if (!inst || inst.enabled === false || (inst.id != null && inst.id !== ${JSON.stringify(event.id)})) return;
  var p = inst.params || {};
  var start = num(ctx.triggerTime, ctx.songPosition);
  var bpm = num(ctx.bpm, 120);
  if (bpm <= 0) bpm = 120;
  var duration = num(p.duration, ${duration})${length?.unit === 'beats' ? ' * (60 / bpm)' : ''};
  if (duration <= 0 || ctx.songPosition >= start + duration) return;
  active.push({ start: start, duration: duration, bpm: bpm, params: p, key: "g" + (++serial) + ":" });
}
function onUpdate(ctx) {
  var dx = 0, dy = 0, rot = 0, zoom = 1, camera = false, live = 0;${fft ? '\n  var spectrum;' : ''}
  for (var i = 0; i < active.length; i++) {
    var t = active[i], seconds = ctx.songPosition - t.start;
    if (ctx.songPosition >= t.start + t.duration) { clearBoxes(t); continue; }
    active[live++] = t;
    if (seconds < 0) { clearBoxes(t); continue; }
    var p = t.params, bpm = ctx.bpm > 0 ? num(ctx.bpm, t.bpm) : t.bpm;${fft ? '\n    if (!spectrum) spectrum = pev.audio.spectrum(64) || [];' : ''}
    ${lines.join('\n    ')}
    t.shown = true;
  }
  active.length = live;
  if (camera) pev.camera.setDelta(dx, dy, rot, zoom > 0.05 && zoom < 20 ? zoom : 1);
  else if (hasCamera) pev.camera.clearDelta();
  hasCamera = camera;
}
`
}

export function blueprint(name: Exclude<Template, 'showcase'>, id: string): { event: EventDef; graph: Graph } {
  const titles = { pulse: '脉冲光晕', shake: '镜头震动', spectrum: '音频频谱', blank: '空白事件' }
  const event: EventDef = {
    id, kind: 'action', category: 'VisualFx', params: [],
    name: { en: name[0].toUpperCase() + name.slice(1), 'zh-CN': titles[name] },
  }
  const graph: Graph = { nodes: [] }
  function add(id: string, type: string, column: number, y: number, inputs: GraphNode['inputs'] = {}) {
    graph.nodes.push({ id, type, x: 248 * column, y, inputs: { ...catalog[type].inputs, ...inputs } })
    return { node: id }
  }
  function param(name: string, title: string, value: number | string, options: Partial<Param> = {}) {
    event.params.push({ name, type: typeof value === 'number' ? 'Float' : 'Color', default: value,
      label: { en: name[0].toUpperCase() + name.slice(1), 'zh-CN': title }, ...options })
  }
  if (name === 'blank') return { event, graph }
  param('duration', '持续秒数', name === 'shake' ? 1 : 4, { unit: 's', min: 0.05, max: 60 })
  if (name === 'pulse') {
    param('color', '脉冲颜色', 'C96A40')
    param('size', '脉冲大小', 0.18, { min: 0.01, max: 0.5 })
    param('cycles', '脉冲次数', 3, { min: 0, max: 32 })
    param('opacity', '不透明度', 0.36, { min: 0, max: 1 })
    const cycles = add('cycles', 'param', 0, 36, { name: 'cycles' })
    const progress = add('progress', 'progress', 0, 222)
    const wave = add('wave', 'wave', 1, 32, { time: progress, cycles })
    const swell = add('swell', 'scale', 2, 32, { value: wave, scale: 0.24, offset: 1 })
    const size = add('size', 'param', 2, 226, { name: 'size' })
    const width = add('width', 'multiply', 3, 104, { a: size, b: swell })
    const halo = add('halo', 'multiply', 4, 0, { a: width, b: 1.5 })
    const tall = add('tall', 'multiply', 4, 148, { a: width, b: 1.5 * 16 / 9 })
    const height = add('height', 'multiply', 4, 296, { a: width, b: 16 / 9 })
    const fade = add('fade', 'envelope', 1, 372, { progress, attack: 0.06, release: 0.16 })
    const opacity = add('opacity', 'param', 1, 560, { name: 'opacity' })
    const alpha = add('alpha', 'multiply', 2, 434, { a: fade, b: opacity })
    const soft = add('soft', 'multiply', 3, 298, { a: alpha, b: 0.24 })
    const color = add('color', 'param', 4, 514, { name: 'color' })
    add('glow', 'overlay', 5, 0, { width: halo, height: tall, alpha: soft, color })
    add('core', 'overlay', 5, 264, { width, height, alpha, color })
    add('glint', 'overlay', 5, 528, { width: halo, height: 0.008, alpha, color: 'FFF5DC' })
  }
  if (name === 'shake') {
    param('strength', '震动强度', 0.32, { min: 0, max: 4 })
    param('speed', '每秒震动次数', 7, { min: 0, max: 40 })
    const time = add('time', 'time', 0, 0)
    const speed = add('speed', 'param', 0, 104, { name: 'speed' })
    const progress = add('progress', 'progress', 0, 254)
    const strength = add('strength', 'param', 1, 430, { name: 'strength' })
    const horizontal = add('horizontal', 'wave', 1, 0, { time, cycles: speed })
    const vertical = add('vertical', 'wave', 2, 140, { time, cycles: speed, phase: 0.25 })
    const fade = add('fade', 'envelope', 1, 242, { progress, attack: 0, release: 1 })
    const power = add('power', 'multiply', 2, 370, { a: strength, b: fade })
    const x = add('x', 'multiply', 3, 0, { a: horizontal, b: power })
    const y = add('y', 'multiply', 3, 174, { a: vertical, b: power })
    const rotation = add('rotation', 'multiply', 4, 310, { a: x, b: 3 })
    add('camera', 'camera', 5, 100, { x, y, rotation })
  }
  if (name === 'spectrum') {
    param('color', '频谱颜色', '41C8AE')
    param('gain', '频谱增益', 4, { min: 0, max: 100 })
    const gain = add('gain', 'param', 0, 558, { name: 'gain' })
    const color = add('color', 'param', 3, 692, { name: 'color' })
    for (const [i, bin] of [0, 1, 2, 4, 8].entries()) {
      const y = i * 246
      const level = add('bin' + i, 'fft', 1, y + 52, { bin, gain })
      const height = add('level' + i, 'clamp', 2, y + 39, { value: level, min: 0.015, max: 0.85 })
      add('bar' + i, 'overlay', 4, y, { x: 0.5 + (i - 2) * 0.09, width: 0.067, height, alpha: 0.86, color })
    }
  }
  return { event, graph }
}
