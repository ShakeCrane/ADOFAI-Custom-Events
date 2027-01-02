import assert from 'node:assert/strict'
import { mkdtemp, readFile, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import test from 'node:test'
import { Client } from '@modelcontextprotocol/sdk/client/index.js'
import { StdioClientTransport } from '@modelcontextprotocol/sdk/client/stdio.js'
import { getSpecDocument } from '../shared/spec.js'
import type { Snapshot } from '../shared/model.js'
import { writeHostEnumFixture } from './host-enums-fixture.js'

// The Studio-over-MCP server must never execute package JavaScript. There is no script-simulation
// tool, and the historical PEV_STUDIO_ALLOW_UNSAFE_SIMULATION opt-in must not resurrect one.
const EXPECTED_TOOLS = [
  'add_asset', 'apply_changes', 'build', 'compile_graph', 'create_project', 'get_capabilities', 'get_reference',
  'import_package', 'list_projects', 'open_project', 'read_source', 'redo', 'simulate_graph', 'undo', 'validate',
]

async function assertScriptSimulationRemoved(client: Client, tools: Array<{ name: string }>) {
  assert.deepEqual(tools.map(tool => tool.name).sort(), EXPECTED_TOOLS)
  assert.ok(!tools.some(tool => tool.name === 'simulate_script'))
  assert.doesNotMatch(JSON.stringify(tools), /simulate_script|PEV_STUDIO_ALLOW_UNSAFE_SIMULATION/i)
  const instructions = client.getInstructions() ?? ''
  assert.ok(instructions.length > 100)
  assert.doesNotMatch(instructions, /simulate_script|PEV_STUDIO_ALLOW_UNSAFE_SIMULATION|node:vm|\bvm\b/i)
  assert.match(instructions, /never executes package JavaScript/i)
  assert.match(instructions, /static validation/i)
  // Calling the removed tool is rejected by the server as unknown; no script is ever evaluated.
  const removed = await client.callTool({ name: 'simulate_script', arguments: { name: 'NoSuchProject', id: 'no.such.event' } })
  assert.equal(removed.isError, true)
  assert.match(JSON.stringify(removed.content), /Tool simulate_script not found/i)
  assert.doesNotMatch(JSON.stringify(removed.content), /is disabled|not a sandbox/i)
  assert.equal(removed.structuredContent, undefined)
}

test('Studio over MCP stdio: discover, transact, simulate graphs and round-trip a package', async t => {
  const root = await mkdtemp(join(tmpdir(), 'pev-mcp-'))
  // Synthetic, non-game-derived enum catalog so Enum: parameters validate without a local game install.
  const hostEnums = await writeHostEnumFixture(root)
  const client = new Client({ name: 'studio-test', version: '1' })
  const errors: Error[] = []
  client.onerror = error => errors.push(error)
  t.after(async () => {
    await client.close()
    await rm(root, { recursive: true, force: true })
    assert.deepEqual(errors, [])
  })
  await client.connect(new StdioClientTransport({
    command: process.execPath, args: process.env.STUDIO_MCP ? [process.env.STUDIO_MCP] : ['--import', 'tsx', 'server/mcp.ts'],
    // Setting the legacy opt-in variable on purpose: it must not expose any script-execution tool.
    cwd: join(import.meta.dirname, '..'), env: { PEV_STUDIO_HOME: root, PEV_HOST_ENUMS_PATH: hostEnums,
      PEV_STUDIO_ALLOW_UNSAFE_SIMULATION: '1',
      ...(process.env.ADOFAI_GAME_DIR ? { ADOFAI_GAME_DIR: process.env.ADOFAI_GAME_DIR } : {}) },
  }))

  async function call<T = Record<string, unknown>>(name: string, args: Record<string, unknown> = {}) {
    const response = await client.callTool({ name, arguments: args })
    assert.ok(!response.isError, JSON.stringify(response.content))
    assert.ok(response.structuredContent)
    return response.structuredContent as T
  }

  const { tools } = await client.listTools()
  await assertScriptSimulationRemoved(client, tools)
  const apply = tools.find(tool => tool.name === 'apply_changes')
  assert.ok(apply)
  assert.match(JSON.stringify(apply.inputSchema.properties?.changes), /removeParameter/)
  assert.ok(tools.some(tool => tool.name === 'get_reference'))

  const capabilities = await call('get_capabilities')
  assert.equal(capabilities.coreVersion, '3.0.0')
  assert.equal(capabilities.studioVersion, '3.0.0')
  assert.ok(Array.isArray(capabilities.templates) && capabilities.templates.includes('pulse'))
  assert.ok(Array.isArray(capabilities.capabilities) && capabilities.capabilities.length === 14)
  assert.ok(Array.isArray(capabilities.controlKeys) && capabilities.controlKeys.length === 10)
  assert.ok(Array.isArray(capabilities.nativeActions) && capabilities.nativeActions.length === 3)
  assert.ok(Array.isArray(capabilities.referenceTopics) && capabilities.referenceTopics.length === 6)
  assert.equal(capabilities.skill, 'skills/pev-event-creator/SKILL.md')
  assert.equal(capabilities.authoringProtocol, 'grilling-interview-then-build')
  assert.deepEqual(capabilities.locales, ['en', 'zh-CN', 'ja', 'ko'])

  const { resources } = await client.listResources()
  assert.equal(resources.length, 6)
  for (const topic of ['overview', 'manifest', 'script-api', 'native-contracts', 'studio-workflow', 'cookbook']) {
    const ref = await call('get_reference', { topic })
    assert.equal(ref.topic, topic)
    assert.ok(typeof ref.markdown === 'string' && ref.markdown.length > 200)
    const read = await client.readResource({ uri: `pev://spec/${topic}` })
    assert.equal(read.contents.length, 1)
    assert.equal((read.contents[0] as { text?: string }).text, ref.markdown)
  }

  const { prompts } = await client.listPrompts()
  assert.deepEqual(prompts.map(p => p.name).sort(), ['audit_event', 'design_event'])
  const designPrompt = await client.getPrompt({ name: 'design_event', arguments: { idea: 'BPM-synced neon pulse' } })
  assert.ok(designPrompt.messages.length >= 1)
  for (const language of ['zh-CN', 'en', 'ja', 'ko']) {
    const localized = await client.getPrompt({ name: 'design_event', arguments: { idea: 'BPM-synced pulse', language } })
    assert.match(JSON.stringify(localized.messages), new RegExp('response language = ' + language))
  }
  const auditPrompt = await client.getPrompt({ name: 'audit_event', arguments: { projectName: 'Test' } })
  assert.ok(auditPrompt.messages.length >= 1)

  assert.deepEqual((await call('list_projects')).projects, [])

  const name = 'Test'
  const initial = await call<Snapshot>('create_project', { name, packageId: 'studio.test', template: 'pulse' })
  const [id] = Object.keys(initial.project.graphs)
  const path = 'script/helper.js'
  const text = '// first line\nconst value = 1;'
  const changes = [{ op: 'package', fields: { version: '1.2.3' } }, { op: 'source', path, text }]
  const edit = { name, revision: initial.revision, changes }
  const preview = await call('apply_changes', { ...edit, dryRun: true })
  assert.ok(Array.isArray(preview.diff))
  assert.deepEqual(new Set(preview.diff), new Set([
    { path: '/manifest/version', before: initial.project.manifest.version, after: '1.2.3' },
    { path: '/sources/script~1helper.js', after: text },
  ]))
  assert.deepEqual(await call('open_project', { name }), initial)
  const edited = await call<Snapshot>('apply_changes', edit)
  assert.equal(edited.author, 'MCP')
  assert.notEqual(edited.revision, initial.revision)
  assert.equal((await call('read_source', { name, path })).text, text)
  for (const dryRun of [false, true]) {
    const stale = await client.callTool({ name: 'apply_changes', arguments: { ...edit, dryRun } })
    assert.partialDeepStrictEqual(stale, { isError: true, structuredContent: { code: 'REVISION_CONFLICT' } })
  }

  const undone = await call<Snapshot>('undo', { name, revision: edited.revision })
  assert.deepEqual(undone.project, initial.project)
  const redone = await call<Snapshot>('redo', { name, revision: undone.revision })
  assert.deepEqual(redone.project, edited.project)

  const frame = await call('simulate_graph', { name, id, seconds: 0.5, bpm: 120, params: { color: '112233' } })
  assert.ok(Array.isArray(frame.boxes) && frame.boxes.some(box => box.color === '112233'))
  const script = await call('compile_graph', { name, id })
  const asset = 'assets/sample.bin'
  const saved = await call<Snapshot>('add_asset', {
    name, revision: redone.revision, path: asset, base64: Buffer.from([0, 255]).toString('base64'),
  })
  assert.equal((await call('validate', { name })).valid, true)
  const build = await call('build', { name, revision: saved.revision })
  assert.match(String(build.contentSha256V1), /^[a-f0-9]{64}$/i)
  assert.ok(typeof build.output === 'string')
  const archive = await readFile(build.output)
  assert.equal(archive.length, build.size)
  const imported = await call<Snapshot>('import_package', { name: 'Roundtrip', base64: archive.toString('base64') })
  assert.equal(imported.project.manifest.version, '1.2.3')
  assert.equal(imported.project.sources[path], text)
  assert.equal(imported.project.sources['script/main.js'], script.text)
  assert.ok(imported.project.assets.includes(asset))

  const unsafe = await client.callTool({ name: 'import_package', arguments: { name: 'Bad', example: '../Pulse.event' } })
  assert.equal(unsafe.isError, true)
  const bundled = await call<Snapshot>('import_package', { name: 'Bundled', example: 'Pulse.event' })
  assert.equal(bundled.project.manifest.packageId, 'pev.pulse')

  // Static pev.* linter blocks nonexistent API calls at validate & build without executing code
  const badProj = await call<Snapshot>('create_project', { name: 'BadApi', packageId: 'audit.negative', template: 'blank' })
  const [badId] = Object.keys(badProj.project.graphs)
  const badSaved = await call<Snapshot>('apply_changes', {
    name: badProj.name,
    revision: badProj.revision,
    changes: [
      { op: 'graph', id: badId, graph: null },
      { op: 'source', path: 'script/main.js', text: 'function onUpdate(ctx) { pev.nonexistent(); }' },
    ],
  })
  const badVal = await call<Record<string, any>>('validate', { name: badProj.name })
  assert.equal(badVal.valid, false)
  assert.ok(badVal.diagnostics.some((d: any) => d.code === 'JS_API_UNKNOWN' && d.severity === 'error'))
  const badBuild = await client.callTool({ name: 'build', arguments: { name: badProj.name, revision: badSaved.revision } })
  assert.equal(badBuild.isError, true)

  const native = await call('get_reference', { topic: 'native-contracts' })
  assert.equal(native.markdown, getSpecDocument('native-contracts').markdown)
  if (process.env.ADOFAI_GAME_DIR) {
    const cookbook = await call('get_reference', { topic: 'cookbook' })
    const code = String(cookbook.markdown).split('```csharp\n')[1].split('```')[0]
    const blank = await call<Snapshot>('create_project', { name: 'Native', packageId: 'demo.native', template: 'blank' })
    const [id] = Object.keys(blank.project.graphs)
    const runtime = { tier: 'native', assembly: 'runtime/Demo.dll', entryType: 'Author.MyEffect.Module' }
    const saved = await call<Snapshot>('apply_changes', { name: blank.name, revision: blank.revision, changes: [
      { op: 'graph', id, graph: null }, { op: 'event', id, fields: { script: null } },
      { op: 'removeFile', path: 'script/main.js' }, { op: 'package', fields: { runtime } },
      { op: 'source', path: 'native/Demo.cs', text: code },
    ] })
    const hybrid = await call<Snapshot>('create_project', { name: 'Hybrid', packageId: 'demo.hybrid', template: 'showcase' })
    for (const { name, revision } of [saved, hybrid]) {
      assert.equal((await call('validate', { name })).valid, true)
      const built = await call('build', { name, revision, buildNative: true })
      assert.match(String(built.sha256), /^[a-f0-9]{64}$/i)
      t.diagnostic(name + ' assembly ' + built.sha256)
    }
  }
})

test('Studio over MCP stdio: no script-simulation tool over default stdio transport and prompts do not mention one', async t => {
  const root = await mkdtemp(join(tmpdir(), 'pev-mcp-default-'))
  const hostEnums = await writeHostEnumFixture(root)
  const client = new Client({ name: 'studio-default-test', version: '1' })
  t.after(async () => {
    await client.close()
    await rm(root, { recursive: true, force: true })
  })
  await client.connect(new StdioClientTransport({
    command: process.execPath,
    args: process.env.STUDIO_MCP ? [process.env.STUDIO_MCP] : ['--import', 'tsx', 'server/mcp.ts'],
    cwd: join(import.meta.dirname, '..'),
    // Deliberately no PEV_STUDIO_ALLOW_UNSAFE_SIMULATION: default deployment.
    env: { PEV_STUDIO_HOME: root, PEV_HOST_ENUMS_PATH: hostEnums,
      ...(process.env.ADOFAI_GAME_DIR ? { ADOFAI_GAME_DIR: process.env.ADOFAI_GAME_DIR } : {}) },
  }))

  const { tools } = await client.listTools()
  await assertScriptSimulationRemoved(client, tools)

  const design = await client.getPrompt({ name: 'design_event', arguments: { idea: 'A short pulse' } })
  const audit = await client.getPrompt({ name: 'audit_event', arguments: { projectName: 'NoSuchProject' } })
  for (const prompt of [design, audit]) {
    const body = JSON.stringify(prompt.messages)
    assert.doesNotMatch(body, /simulate_script|PEV_STUDIO_ALLOW_UNSAFE_SIMULATION|node:vm|Node vm/i)
    assert.match(body, /never executes package JavaScript/i)
    assert.match(body, /unverified/i)
    assert.match(body, /validate/i)
  }
})
