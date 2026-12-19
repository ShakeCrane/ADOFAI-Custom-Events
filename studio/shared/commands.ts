import { z } from 'zod'
import { showcase } from './showcase.js'
import { blueprint, compileGraph } from './graph.js'
import { eventsOf, type Project, type Template } from './model.js'

const text = z.string().min(1)
const fields = z.record(z.string(), z.unknown())
const template = z.enum(['pulse', 'shake', 'spectrum', 'blank'])
export const projectTemplate = template.or(z.literal('showcase'))
const node = z.object({
  id: text, type: text, x: z.number(), y: z.number(),
  inputs: z.record(text, z.union([z.string(), z.number(), z.object({ node: text })])),
})
export const changeSchema = z.discriminatedUnion('op', [
  z.object({ op: z.literal('package'), fields }),
  z.object({ op: z.literal('manifest'), manifest: fields }),
  z.object({ op: z.literal('addEvent'), id: text, template }),
  z.object({ op: z.literal('removeEvent'), id: text }),
  z.object({ op: z.literal('event'), id: text, fields }),
  z.object({ op: z.literal('parameter'), id: text, name: text, fields, replace: z.boolean().optional() }),
  z.object({ op: z.literal('removeParameter'), id: text, name: text }),
  z.object({ op: z.literal('graph'), id: text, graph: z.object({ nodes: z.array(node) }).nullable() }),
  z.object({ op: z.literal('node'), id: text, node }),
  z.object({ op: z.literal('removeNode'), id: text, nodeId: text }),
  z.object({ op: z.literal('connect'), id: text, from: text, to: text, input: text }),
  z.object({ op: z.literal('source'), path: text, text: z.string() }),
  z.object({ op: z.literal('removeFile'), path: text }),
])
export type Change = z.infer<typeof changeSchema>

export function newProject(packageId: string, template: Template): Project {
  if (template === 'showcase') return showcase(packageId)
  const { event, graph } = blueprint(template, packageId)
  return {
    format: 1, graphs: { [event.id]: graph }, assets: [], sources: {},
    manifest: {
      schema: 2, packageId, version: '1.0.0', runtime: { tier: 'script', script: 'script/main.js' },
      events: [event],
    },
  }
}

// Only use paths generated here if there is no existing entry with that name.
// The first script can also serve as the package default (required by schema 2).
export function scriptPath(project: Project, index: number) {
  const used = new Set([...project.assets, ...Object.keys(project.sources)].map(p => p.toLowerCase()))
  const base = index === 0 ? 'main' : 'event-' + (index + 1)
  let path = 'script/' + base + '.js'
  for (let i = 1; used.has(path.toLowerCase()); i++) path = 'script/' + base + '-' + i + '.js'
  return path
}

export function materialize(source: Project): Project {
  const p = structuredClone(source)
  for (const [index, event] of eventsOf(p).entries()) {
    if (!Object.hasOwn(p.graphs, event.id)) continue
    const runtime = p.manifest.runtime ??= { tier: 'script' }
    const path = scriptPath(p, index)
    const script = compileGraph(p.graphs[event.id], event)
    p.sources[path] = script
    event.script = path
    if (!runtime.script || !Object.hasOwn(p.sources, runtime.script)) runtime.script = path
  }
  return p
}

function splitManifest(p: Project) {
  if (p.manifest.events?.length) return
  const { schema, packageId, version, runtime, capabilities, settings, events, ...event } = p.manifest
  p.manifest = { schema, packageId: packageId ?? event.id, version, runtime, capabilities, settings, events: [event] }
}

function edit(p: Project, c: Change) {
  switch (c.op) {
    case 'package': p.manifest = { ...p.manifest, ...c.fields }; return
    case 'manifest': p.manifest = c.manifest; return
    case 'source': p.sources = { ...p.sources, [c.path]: c.text }; return
    case 'removeFile':
      delete p.sources[c.path]
      p.assets = p.assets.filter(path => path !== c.path)
      return
    case 'addEvent': {
      if (p.manifest.runtime?.tier === 'native') throw Error('添加脚本事件前，请先切换为混合包')
      if (eventsOf(p).some(e => e.id === c.id)) throw Error('事件 ID 已存在')
      splitManifest(p)
      const { event, graph } = blueprint(c.template, c.id)
      p.manifest.events.push(event)
      p.graphs = { ...p.graphs, [c.id]: graph }
      return
    }
  }
  const events = eventsOf(p)
  const event = events.find(e => e.id === c.id)
  if (!event) throw Error('找不到事件：' + c.id)
  const graph = Object.hasOwn(p.graphs, c.id) ? p.graphs[c.id] : undefined
  switch (c.op) {
    case 'removeEvent':
      if (events.length === 1) throw Error('至少保留一个事件')
      p.manifest.events = events.filter(e => e !== event)
      delete p.graphs[c.id]
      return
    case 'event': {
      const next = { ...event, ...c.fields }
      if (c.fields.preferredSlot === null) delete next.preferredSlot
      if (next.id !== event.id) {
        if (!next.id || events.some(e => e.id === next.id)) throw Error('事件 ID 为空或重复')
        if (graph) { delete p.graphs[c.id]; p.graphs = { ...p.graphs, [next.id]: graph } }
      }
      if (event === p.manifest) p.manifest = next
      else events[events.indexOf(event)] = next
      return
    }
    case 'parameter': {
      const params = event.params ??= []
      const index = params.findIndex(k => k.name === c.name)
      const base = !c.replace && params[index] ? params[index] : { name: c.name, type: 'Float' }
      const next = { ...base, ...c.fields }
      if (next.name !== c.name && params.some(k => k.name === next.name)) throw Error('参数名重复')
      if (index < 0) params.push(next)
      else params[index] = next
      if (next.name !== c.name) {
        for (const n of graph?.nodes ?? []) if (n.type === 'param' && n.inputs.name === c.name) n.inputs.name = next.name
        for (const k of params) for (const key of ['showIf', 'hideIf']) {
          const pairs = Array.isArray(k[key]) ? k[key] : []
          for (let i = 0; i < pairs.length; i += 2) if (pairs[i] === c.name) pairs[i] = next.name
        }
      }
      return
    }
    case 'removeParameter': event.params = (event.params ?? []).filter(k => k.name !== c.name); return
    case 'graph':
      if (c.graph) p.graphs = { ...p.graphs, [c.id]: c.graph }
      else if (graph) {
        const path = scriptPath(p, events.indexOf(event))
        p.sources[path] = compileGraph(graph, event)
        event.script = path
        const runtime = p.manifest.runtime ??= { tier: 'script' }
        if (!Object.hasOwn(p.sources, runtime.script)) runtime.script = path
        delete p.graphs[c.id]
      }
      return
  }
  if (!graph) throw Error('此事件没有行为图')
  if (c.op === 'node') {
    const i = graph.nodes.findIndex(n => n.id === c.node.id)
    if (i === -1) graph.nodes.push(c.node)
    else graph.nodes[i] = c.node
  } else if (c.op === 'removeNode') {
    graph.nodes = graph.nodes.filter(n => n.id !== c.nodeId)
    for (const n of graph.nodes) for (const [key, v] of Object.entries(n.inputs)) {
      if (typeof v === 'object' && v.node === c.nodeId) delete n.inputs[key]
    }
  } else {
    const target = graph.nodes.find(n => n.id === c.to)
    if (!target || !graph.nodes.some(n => n.id === c.from)) throw Error('连线引用了不存在的节点')
    target.inputs = { ...target.inputs, [c.input]: { node: c.from } }
  }
}

export function applyChanges(source: Project, changes: Change[]): Project {
  const project = structuredClone(source)
  for (const change of changes) edit(project, change)
  return project
}
