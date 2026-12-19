import { lstat, readFile } from 'node:fs/promises'
import { McpServer } from '@modelcontextprotocol/sdk/server/mcp.js'
import { StdioServerTransport } from '@modelcontextprotocol/sdk/server/stdio.js'
import type { CallToolResult } from '@modelcontextprotocol/sdk/types.js'
import { z } from 'zod'
import { changeSchema } from '../shared/commands.js'
import { catalog, compileGraph, simulateGraph } from '../shared/graph.js'
import { eventsOf } from '../shared/model.js'
import { Conflict, Workspace } from './workspace.js'

const workspace = new Workspace()
const author = 'MCP'
const server = new McpServer({ name: 'pev-studio', version: '0.1.0' }, {
  instructions: 'Start with get_capabilities and open_project. Use the latest revision for each write or build. On conflict, reopen and review the changes before retrying.',
})
const readOnly = { readOnlyHint: true }
const text = z.string().min(1)
const project = { name: text.describe('Studio project name') }
const versioned = { ...project, revision: text.describe('Current project revision') }
const event = { ...project, id: text.describe('Event ID') }
const path = text.describe('Package-relative path using /')
const template = z.enum(['pulse', 'shake', 'spectrum', 'blank', 'showcase'])
const example = z.enum(['BlackHole.event', 'CameraWarp.event', 'ColorGrading.event', 'NoiseField.event',
  'Pulse.event', 'ScreenShake.event', 'Video.event'])

function result(data: Record<string, unknown>): CallToolResult {
  return { structuredContent: data, content: [{ type: 'text', text: JSON.stringify(data) }] }
}

async function atRevision(run: () => Promise<Record<string, unknown>>): Promise<CallToolResult> {
  try { return result(await run()) }
  catch (error) {
    if (!(error instanceof Conflict)) throw error
    return { ...result({ code: 'REVISION_CONFLICT', message: error.message }), isError: true }
  }
}

server.registerTool('get_capabilities', {
  description: 'Discover event templates, bundled packages, graph node signatures and the PEV script API.',
  annotations: readOnly,
}, () => result({
  templates: template.options, examples: example.options, nodes: catalog,
  scriptCapabilities: ['storage.v2', 'storage.lossless-placeholder', 'storage.clipboard-cross-chart', 'runtime.stable-floor-order'],
  callbacks: ['onCompile(instances)', 'onStart(instances)', 'onTrigger(instance, ctx)', 'onUpdate(ctx)',
    'onLateUpdate(ctx)', 'onPause(paused)', 'onRewind(ctx)', 'onEditorPreview(instances, dt)', 'onDispose()'],
  signatures: [
    'pev.log(message)', 'pev.clock()', 'pev.chart.info()', 'pev.chart.getTile(floor)', 'pev.chart.floorToSeconds(floor)',
    'pev.chart.beatsToSeconds(beats, floor)', 'pev.chart.secondsToBeats(seconds, floor)',
    'pev.chart.resolveTargetFloor(source, relativeTo, offset)', 'pev.audio.spectrum(bins)',
    'pev.camera.setDelta(dx, dy, rotation, zoom)', 'pev.camera.clearDelta()',
    'pev.native.trigger(type, floor, props)', 'pev.native.emitCompile(floor, type, props)',
    'pev.overlay.setBox(key, opts)', 'pev.overlay.clearBox(key)', 'pev.decoration.projectViewport(uid)',
    'pev.decoration.setShader(uid, bundlePath, shaderName, uniforms)', 'pev.decoration.clearShader(uid)',
    'pev.controls.set(key, value, priority)', 'pev.controls.get(key)', 'pev.controls.clear()',
  ],
}))

server.registerTool('list_projects', {
  description: 'List Studio project names.', annotations: readOnly,
}, async () => result({ projects: await workspace.list() }))

server.registerTool('open_project', {
  description: 'Read the latest snapshot with revision, manifest, graphs, sources, asset paths, diagnostics and history flags.',
  inputSchema: project, annotations: readOnly,
}, async ({ name }) => result(await workspace.open(name)))

server.registerTool('create_project', {
  description: 'Create a project from an event template and return its snapshot.',
  inputSchema: { ...project, packageId: text, template },
}, async ({ name, packageId, template }) => result(await workspace.create(name, packageId, template)))

server.registerTool('import_package', {
  description: 'Import a .event archive into a new project. Specify exactly one of base64 or a bundled example filename.',
  inputSchema: z.strictObject({ ...project, base64: z.base64().min(1).optional(), example: example.optional() }),
}, async ({ name, base64, example }) => {
  if ((base64 === undefined) === (example === undefined)) throw Error('Provide exactly one of base64 or example')
  if (base64 !== undefined) return result(await workspace.importPackage(name, Buffer.from(base64, 'base64')))
  const url = new URL('../../template-events/' + example, import.meta.url)
  if (!(await lstat(url)).isFile()) throw Error('Expected a regular bundled package')
  return result(await workspace.importPackage(name, await readFile(url)))
})

// JSON Pointer paths keep source filenames and event IDs unambiguous in previews.
type Delta = { path: string; before: unknown; after: unknown }
function diff(before: unknown, after: unknown, path = ''): Delta[] {
  if (before === after) return []
  if (!before || !after || typeof before !== 'object' || typeof after !== 'object' ||
      Array.isArray(before) !== Array.isArray(after)) return [{ path, before, after }]
  const a = new Map(Object.entries(before)), b = new Map(Object.entries(after))
  return [...new Set([...a.keys(), ...b.keys()])].flatMap(key =>
    diff(a.get(key), b.get(key), path + '/' + key.replaceAll('~', '~0').replaceAll('/', '~1')))
}

server.registerTool('apply_changes', {
  description: 'Apply ordered changes as one undoable transaction. Use op:source to write text and graph:null to detach generated code. Set dryRun to preview a diff and diagnostics without saving.',
  inputSchema: z.strictObject({ ...versioned, changes: changeSchema.array().min(1), dryRun: z.boolean().default(false) }),
}, ({ name, revision, changes, dryRun }) => atRevision(async () => {
  if (!dryRun) return workspace.apply(name, revision, changes, author)
  const before = await workspace.open(name)
  if (before.revision !== revision) throw new Conflict()
  const preview = await workspace.apply(name, revision, changes, author, true)
  return { name, revision, dryRun, diagnostics: preview.diagnostics, diff: diff(before.project, preview.project) }
}))

for (const direction of ['undo', 'redo'] as const) {
  server.registerTool(direction, {
    description: direction === 'undo' ? 'Undo the last project transaction.' : 'Redo the last undone transaction.',
    inputSchema: versioned,
  }, ({ name, revision }) => atRevision(() => workspace.history(name, revision, direction, author)))
}

server.registerTool('read_source', {
  description: 'Read a stored text source by package path. Use compile_graph for generated scripts.',
  inputSchema: { ...project, path }, annotations: readOnly,
}, async ({ name, path }) => {
  const { project, revision } = await workspace.open(name)
  if (!Object.hasOwn(project.sources, path)) throw Error('Source not found: ' + path)
  return result({ revision, path, text: project.sources[path] })
})

server.registerTool('validate', {
  description: 'Return current project diagnostics without building.', inputSchema: project, annotations: readOnly,
}, async ({ name }) => {
  const { revision, diagnostics } = await workspace.open(name)
  return result({ revision, valid: !diagnostics.some(d => d.severity === 'error'), diagnostics })
})

async function openGraph(name: string, id: string) {
  const { revision, project } = await workspace.open(name)
  const event = eventsOf(project).find(e => e.id === id)
  if (!event) throw Error('Unknown event: ' + id)
  if (!Object.hasOwn(project.graphs, id)) throw Error('Event has no graph: ' + id)
  return { revision, graph: project.graphs[id], event: { ...event, params: event.params ?? [] } }
}

server.registerTool('simulate_graph', {
  description: 'Preview camera and overlays at seconds since trigger, with optional parameter overrides and spectrum bins.',
  inputSchema: {
    ...event, seconds: z.number().default(0), bpm: z.number().positive().default(120),
    params: z.record(z.string(), z.unknown()).optional(), spectrum: z.array(z.number()).optional(),
  }, annotations: readOnly,
}, async ({ name, id, ...ctx }) => {
  const { revision, graph, event } = await openGraph(name, id)
  return result({ revision, ...simulateGraph(graph, event, ctx) })
})

server.registerTool('compile_graph', {
  description: 'Read the JavaScript generated for an event without detaching the graph.',
  inputSchema: event, annotations: readOnly,
}, async ({ name, id }) => {
  const { revision, graph, event } = await openGraph(name, id)
  return result({ revision, text: compileGraph(graph, event) })
})

server.registerTool('add_asset', {
  description: 'Add a binary file at a new package-relative path and return the snapshot.',
  inputSchema: { ...versioned, path, base64: z.base64() },
}, ({ name, revision, path, base64 }) =>
  atRevision(() => workspace.addAsset(name, revision, path, Buffer.from(base64, 'base64'), author)))

server.registerTool('build', {
  description: 'Build a .event archive and return its output path, size and hashes. Enable buildNative only for trusted native sources.',
  inputSchema: { ...versioned, buildNative: z.boolean().default(false) },
}, ({ name, revision, buildNative }) => atRevision(() => workspace.build(name, revision, buildNative)))

await server.connect(new StdioServerTransport())
