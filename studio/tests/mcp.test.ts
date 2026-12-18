import assert from 'node:assert/strict'
import { mkdtemp, readFile, rm } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import test from 'node:test'
import { Client } from '@modelcontextprotocol/sdk/client/index.js'
import { StdioClientTransport } from '@modelcontextprotocol/sdk/client/stdio.js'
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
    cwd: join(import.meta.dirname, '..'), env: { PEV_STUDIO_HOME: root },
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
  const capabilities = await call('get_capabilities')
  assert.ok(Array.isArray(capabilities.templates) && capabilities.templates.includes('pulse'))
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
})
