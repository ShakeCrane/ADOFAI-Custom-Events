import { lstat, readFile } from 'node:fs/promises'
import { McpServer } from '@modelcontextprotocol/sdk/server/mcp.js'
import { StdioServerTransport } from '@modelcontextprotocol/sdk/server/stdio.js'
import type { CallToolResult } from '@modelcontextprotocol/sdk/types.js'
import { z } from 'zod'
import { changeSchema } from '../shared/commands.js'
import { catalog, compileGraph, simulateGraph } from '../shared/graph.js'
import { eventsOf } from '../shared/model.js'
import {
  CAPABILITIES,
  CATEGORIES,
  CONTRACT_VERSION,
  CONTROL_KEYS,
  CORE_VERSION,
  EXAMPLE_INDEX,
  INTENT_MATRIX,
  MANIFEST_SCHEMA,
  NATIVE_ACTIONS,
  PARAM_TYPES,
  SANDBOX_LIMITS,
  SCRIPT_CALLBACKS,
  SCRIPT_CAPABILITIES,
  SCRIPT_SIGNATURES,
  SPEC_DOCUMENTS,
  SPEC_TOPICS,
  STUDIO_VERSION,
  getSpecDocument,
  type SpecTopic,
} from '../shared/spec.js'
import { Conflict, Workspace } from './workspace.js'
import { simulateScript } from './simulate.js'

const workspace = new Workspace()
const author = 'MCP'
const server = new McpServer({ name: 'pev-studio', version: STUDIO_VERSION }, {
  instructions: [
    `You are connected to PEV Studio ${STUDIO_VERSION} targeting PEV.Core ${CORE_VERSION} candidate (not LTS) (ABI v${CONTRACT_VERSION}, manifest schema ${MANIFEST_SCHEMA}).`,
    'Recommended workflow:',
    '0. For guided authoring, the package bundles skills/pev-event-creator/SKILL.md. Read it in place, or install it only when the user explicitly asks; follow its grilling interview before writing code. Respond in the user language (zh-CN, en, ja, ko are supported manifest locales).',
    '1. Call get_capabilities first; call get_reference(topic) (or read pev://spec/<topic> resources) before writing code: start with "overview", then "manifest" plus "script-api" or "native-contracts" as needed.',
    '2. Align intent with the user before implementing: confirm carrier kind (action vs decoration), tier (prefer zero-prompt "script" unless native C# capabilities are genuinely required), timing (beats vs seconds), rewind/preview expectations, and requested localization.',
    '3. Prefer native ADOFAI parameters (Choice, Float, Bool, Color, Tile, Enum:Ease, File, Note) and standard decoration inheritance (defaultTag: "", scale [100,100] = 1x1 tile); add localized names/labels for en/zh-CN/ja/ko when the user wants multi-language authoring.',
    '4. Always pass the latest project revision to every write/build call; preview edits with apply_changes(dryRun: true) before committing. On REVISION_CONFLICT, call open_project, review changes, merge, and retry.',
    '5. Run validate (which statically checks manifest rules and pev.* script APIs without running code). Then run simulate_graph for graphs and compile_graph to inspect generated JS. Do not call simulate_script by default: it is disabled because Node vm is NOT a security boundary. Only a human may explicitly opt in with PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1 for a self-authored or audited script; an agent must never enable it or request enabling it for imported/untrusted packages. Call build only after validation passes; set buildNative: true only for trusted C# sources when ADOFAI_GAME_DIR is configured.',
  ].join('\n'),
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
const specTopic = z.enum(SPEC_TOPICS as [SpecTopic, ...SpecTopic[]])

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
  description: 'Discover PEV.Core 3.0.0 candidate capabilities, control keys, whitelisted native actions, manifest parameter types, sandbox limits, graph nodes, templates, bundled example index, intent decision matrix, and reference topics.',
  annotations: readOnly,
}, () => result({
  coreVersion: CORE_VERSION,
  contractVersion: CONTRACT_VERSION,
  manifestSchema: MANIFEST_SCHEMA,
  studioVersion: STUDIO_VERSION,
  templates: template.options,
  examples: example.options,
  exampleIndex: EXAMPLE_INDEX,
  skill: 'skills/pev-event-creator/SKILL.md',
  authoringProtocol: 'grilling-interview-then-build',
  locales: ['en', 'zh-CN', 'ja', 'ko'],
  nodes: catalog,
  scriptCapabilities: SCRIPT_CAPABILITIES,
  capabilities: CAPABILITIES,
  callbacks: SCRIPT_CALLBACKS.map(c => c.signature),
  callbackDetails: SCRIPT_CALLBACKS,
  signatures: SCRIPT_SIGNATURES,
  controlKeys: CONTROL_KEYS,
  nativeActions: NATIVE_ACTIONS,
  categories: CATEGORIES,
  paramTypes: PARAM_TYPES,
  sandboxLimits: SANDBOX_LIMITS,
  intentMatrix: INTENT_MATRIX,
  referenceTopics: SPEC_TOPICS.map(topic => ({
    topic,
    uri: SPEC_DOCUMENTS[topic].uri,
    title: SPEC_DOCUMENTS[topic].title,
    summary: SPEC_DOCUMENTS[topic].summary,
  })),
}))

server.registerTool('get_reference', {
  description: 'Read authoritative PEV 3.0.0 candidate specification documentation by topic ("overview", "manifest", "script-api", "native-contracts", "studio-workflow", "cookbook"). Use this to avoid guessing APIs, limits, control keys, or manifest rules.',
  inputSchema: { topic: specTopic.describe('Specification topic to read') },
  annotations: readOnly,
}, ({ topic }) => {
  const doc = getSpecDocument(topic)
  return {
    structuredContent: {
      topic: doc.topic,
      uri: doc.uri,
      title: doc.title,
      summary: doc.summary,
      markdown: doc.markdown,
      data: doc.data,
    },
    content: [{ type: 'text', text: doc.markdown }],
  }
})

for (const topic of SPEC_TOPICS) {
  const doc = SPEC_DOCUMENTS[topic]
  server.registerResource(
    `pev-spec-${topic}`,
    doc.uri,
    { title: doc.title, description: doc.summary, mimeType: 'text/markdown' },
    async uri => ({
      contents: [{ uri: uri.href, mimeType: 'text/markdown', text: doc.markdown }],
    }),
  )
}

server.registerPrompt('design_event', {
  title: 'Design a PEV 3.0.0 .event Package from User Intent',
  description: 'Guides an AI agent to align user intent with candidate PEV.Core 3.0.0 capabilities, pick the right tier and carrier kind, and author a clean .event package via PEV Studio.',
  argsSchema: {
    idea: text.describe('Natural-language description of the custom ADOFAI event the user wants to create'),
    preferNoPrompt: z.enum(['yes', 'no', 'auto']).optional().describe('Whether to prefer zero-prompt script tier over native C#'),
    language: z.enum(['zh-CN', 'en', 'ja', 'ko']).optional().describe('Preferred response and primary label language'),
  },
}, ({ idea, preferNoPrompt = 'auto', language = 'zh-CN' }) => ({
  description: 'Intent-aligned PEV 3.0.0 .event design and implementation workflow',
  messages: [{
    role: 'user',
    content: {
      type: 'text',
      text: [
        `Design and build a PEV ${CORE_VERSION} candidate .event package for ADOFAI based on this request:`,
        `> ${idea}`,
        '',
        `Preferences: zero-prompt script preference = ${preferNoPrompt}; response language = ${language}.`,
        '',
        'Follow this strict protocol:',
        '1. Call `get_capabilities` and `get_reference({ topic: "overview" })` first. Then fetch `manifest` plus `script-api` (for script/hybrid) or `native-contracts` (for native/hybrid) and `cookbook`.',
        '2. Map the user intent against the Intent-to-Architecture Decision Matrix. If any high-impact choice is ambiguous (action vs decoration carrier, script vs native tier, beats vs seconds timing, stacking vs replacing overlapping triggers, or editor preview behavior), briefly propose sensible defaults and confirm with the user before writing code.',
        '3. Check whether one of the 7 bundled official examples (`exampleIndex`) or Studio templates (`pulse`, `shake`, `spectrum`, `blank`, `showcase`) is a close structural match.',
        '4. Author inside PEV Studio using `create_project` or `import_package`, preview changes with `apply_changes({ dryRun: true })`, commit cleanly, and verify with `validate` plus `simulate_graph` / `compile_graph` for graphs. Do NOT call `simulate_script` by default: it is disabled because Node vm is NOT a security boundary. Only a human who explicitly set `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1` may run it on a self-authored/audited script; never enable or request enabling it for imported/untrusted packages, and never present it as a required step.',
        '5. Verify all 6 Iron Rules and Top 14 Pitfalls (especially `defaultTag: ""`, `isStartReplay` guard, `onRewind`/`Dispose` cleanup, `session.ResourceOwnerId` for native, `capabilities.optional` for editor/export capabilities, and `100% = 1x1 tile` for decorations) before running `build`.',
      ].join('\n'),
    },
  }],
}))

server.registerPrompt('audit_event', {
  title: 'Audit an Existing PEV Studio Project Against PEV 3.0.0 candidate Rules',
  description: 'Systematically checks an existing PEV Studio project for manifest errors, rewind/replay bugs, resource leaks, sandbox limits, and native carrier pitfalls.',
  argsSchema: {
    projectName: text.describe('Studio project name to inspect and audit'),
  },
}, ({ projectName }) => ({
  description: `Audit PEV Studio project "${projectName}" against candidate PEV.Core ${CORE_VERSION} rules`,
  messages: [{
    role: 'user',
    content: {
      type: 'text',
      text: [
        `Audit the PEV Studio project "${projectName}" against candidate PEV.Core ${CORE_VERSION} rules:`,
        '1. Call `open_project`, `validate`, and `get_reference({ topic: "cookbook" })` (plus `manifest` and `script-api` or `native-contracts` matching the project tier).',
        '2. Read every source file (`read_source` or `compile_graph`) and inspect `manifest.json`. Do NOT call `simulate_script` by default: it is disabled because Node vm is NOT a security boundary. An agent must never enable it or request enabling it for imported/untrusted packages. Only when a human has explicitly set `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1` for a self-authored/audited script may you use it to check runtime execution, `rewindCheck.clean`, and `startReplayCheck`; otherwise report runtime execution as unverified and rely on static validation.',
        '3. Verify each check and report concrete pass/fail findings with exact file/path references:',
        '   - Manifest schema 2 compliance, localized names/labels, valid categories, non-empty Choice defaults, zero reserved param collisions, `decoration.defaultTag` empty, no custom `groups` on decorations, no `editor.*`/`export.*` in `capabilities.required`.',
        '   - Lifecycle & reversibility: clean reset in `onRewind`/`OnRewind` and `onDispose`/`Dispose`, `ctx.isStartReplay` guard on one-shot triggers, pause freezing, BPM/beats scaling.',
        '   - Resource & security hygiene: bounded overlay/quad pools, sandbox budgets, `session.ResourceOwnerId` (never raw `PackageId`) on native registrations, `HideFlags.HideAndDontSave`, single-transaction drag edits with `TrySet`, `IExportAssetProvider` for non-`File` sidecars.',
        '   - Native decoration fidelity (if `kind: "decoration"`): `NativeRenderer.transform` for `pivotOffset`, `100% = 1x1 tile` sizing + transparent carrier sprite, unclipped viewport projection.',
        '4. Propose minimal fixes via `apply_changes({ dryRun: true })` and wait for confirmation (or apply if requested).',
      ].join('\n'),
    },
  }],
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

server.registerTool('simulate_script', {
  description: 'UNSAFE ONLY WITH TRUSTED SOURCES: executes the event\'s JavaScript in-process through Node vm, which is NOT a security boundary. Default disabled. Set PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1 for a human who authored/audited the script to opt in. Tests onCompile/onStart/onTrigger/onUpdate/onLateUpdate/onPause/onRewind/isStartReplay/onEditorPreview.',
  inputSchema: {
    ...event,
    params: z.record(z.string(), z.unknown()).optional().describe('Optional parameter overrides merged over manifest defaults'),
    floor: z.number().int().min(0).max(4095).optional().describe('Floor index where the simulated instance sits (default 4)'),
    tileCount: z.number().int().min(2).max(4096).optional().describe('Simulated chart tile count (default 64)'),
    bpm: z.number().positive().optional().describe('Simulated chart BPM (default 120)'),
    durationSeconds: z.number().positive().max(30).optional().describe('Simulated playback window in seconds (default 2.0)'),
    stepSeconds: z.number().positive().max(1).optional().describe('Frame deltaTime in seconds (default 0.1)'),
    spectrum: z.array(z.number()).optional().describe('Optional FFT spectrum bins for pev.audio.spectrum'),
    testStartReplay: z.boolean().optional().describe('Check that isStartReplay=true does not fire pev.native.trigger (default true)'),
    testPause: z.boolean().optional().describe('Exercise onPause(true/false) (default true)'),
    testEditorPreview: z.boolean().optional().describe('Exercise onEditorPreview in a separate sandbox (default true)'),
  },
  annotations: { readOnlyHint: false, destructiveHint: true, openWorldHint: true },
}, async ({ name, id, ...opts }) => {
  if (process.env.PEV_STUDIO_ALLOW_UNSAFE_SIMULATION !== '1')
    throw Error('simulate_script is disabled: Node vm is not a sandbox for untrusted code. Use the static validator, or a human must set PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1 for self-authored/audited scripts only.')
  const { revision, project } = await workspace.open(name)
  const ev = eventsOf(project).find(e => e.id === id)
  if (!ev) throw Error('Unknown event: ' + id)
  let scriptSource: string
  let scriptPath: string
  if (Object.hasOwn(project.graphs, id)) {
    scriptSource = compileGraph(project.graphs[id], { ...ev, params: ev.params ?? [] })
    scriptPath = `<compiled-graph:${id}>`
  } else {
    const candidate = (typeof ev.script === 'string' && ev.script.trim()) ||
      (typeof project.manifest.runtime?.script === 'string' && project.manifest.runtime.script.trim()) || ''
    if (!candidate || !Object.hasOwn(project.sources, candidate)) {
      throw Error(`Event "${id}" has no graph or JavaScript source to simulate`)
    }
    scriptPath = candidate
    scriptSource = project.sources[candidate]
  }
  const packageFiles = new Set([...Object.keys(project.sources), ...project.assets].map(p => p.toLowerCase()))
  const report = simulateScript({
    scriptSource,
    event: { ...ev, params: ev.params ?? [] },
    packageFiles,
    ...opts,
  })
  return result({ revision, scriptPath, ...report })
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
