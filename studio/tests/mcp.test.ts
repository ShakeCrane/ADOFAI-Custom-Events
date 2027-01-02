import assert from 'node:assert/strict'
import { mkdtemp, readFile, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import test from 'node:test'
import { Client } from '@modelcontextprotocol/sdk/client/index.js'
import { StdioClientTransport } from '@modelcontextprotocol/sdk/client/stdio.js'
import { getSpecDocument } from '../shared/spec.js'
import type { Snapshot } from '../shared/model.js'

test('Studio over MCP stdio: discover, transact, simulate and round-trip a package', async t => {
  const root = await mkdtemp(join(tmpdir(), 'pev-mcp-'))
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
    cwd: join(import.meta.dirname, '..'), env: { PEV_STUDIO_HOME: root, PEV_STUDIO_ALLOW_UNSAFE_SIMULATION: '1',
      ...(process.env.ADOFAI_GAME_DIR ? { ADOFAI_GAME_DIR: process.env.ADOFAI_GAME_DIR } : {}) },
  }))

  async function call<T = Record<string, unknown>>(name: string, args: Record<string, unknown> = {}) {
    const response = await client.callTool({ name, arguments: args })
    assert.ok(!response.isError, JSON.stringify(response.content))
    assert.ok(response.structuredContent)
    return response.structuredContent as T
  }

  const { tools } = await client.listTools()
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

  // simulate_script works on both graph projects and handwritten scripts over MCP stdio
  const simPulse = await call<Record<string, any>>('simulate_script', { name, id, durationSeconds: 1.0, stepSeconds: 0.2 })
  assert.equal(simPulse.ok, true)
  assert.equal(simPulse.rewindCheck.clean, true)
  assert.ok(simPulse.play.peakVisibleBoxes >= 1)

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
  const badSim = await call<Record<string, any>>('simulate_script', { name: badProj.name, id: badId, durationSeconds: 0.2, stepSeconds: 0.1 })
  assert.equal(badSim.ok, false)
  assert.equal(badSim.errors[0].stage, 'onUpdate')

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

test('Studio over MCP stdio: simulate_script is refused by default and prompts do not require it', async t => {
  const root = await mkdtemp(join(tmpdir(), 'pev-mcp-default-'))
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
    env: { PEV_STUDIO_HOME: root, ...(process.env.ADOFAI_GAME_DIR ? { ADOFAI_GAME_DIR: process.env.ADOFAI_GAME_DIR } : {}) },
  }))

  const { tools } = await client.listTools()
  const simulate = tools.find(tool => tool.name === 'simulate_script')
  assert.ok(simulate)
  assert.equal(simulate.annotations?.readOnlyHint, false)
  assert.equal(simulate.annotations?.destructiveHint, true)
  assert.match(String(simulate.description), /disabled by default|not a security boundary/i)
  const refused = await client.callTool({ name: 'simulate_script', arguments: { name: 'NoSuchProject', id: 'no.such.event' } })
  assert.equal(refused.isError, true)
  assert.match(JSON.stringify(refused.content), /simulate_script is disabled|not a sandbox/i)

  const design = await client.getPrompt({ name: 'design_event', arguments: { idea: 'A short pulse' } })
  const audit = await client.getPrompt({ name: 'audit_event', arguments: { projectName: 'NoSuchProject' } })
  for (const prompt of [design, audit]) {
    const body = JSON.stringify(prompt.messages)
    assert.match(body, /Do NOT call `simulate_script` by default/)
    assert.match(body, /PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1/)
    assert.match(body, /not a security boundary/i)
  }
})
