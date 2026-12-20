import { spawn } from 'node:child_process'
import { createInterface } from 'node:readline'
import assert from 'node:assert/strict'
import { mkdtemp, rm, symlink } from 'node:fs/promises'
import { join } from 'node:path'
import { tmpdir } from 'node:os'
import test from 'node:test'
import { Workspace } from '../server/workspace.js'

test('game worker: UTF-8, revision conflict, recovery, compiled script, package import', async t => {
  const root = await mkdtemp(join(tmpdir(), '工坊-'))
  const child = spawn(process.execPath, process.env.STUDIO_BRIDGE ? [process.env.STUDIO_BRIDGE] :
    ['--import', 'tsx', 'server/bridge.ts'], {
    cwd: join(import.meta.dirname, '..'), env: { ...process.env, PEV_STUDIO_HOME: root }, stdio: ['pipe', 'pipe', 'inherit'],
  })
  const lines = createInterface({ input: child.stdout })[Symbol.asyncIterator]()
  t.after(async () => {
    child.stdin.end()
    await rm(root, { force: true, recursive: true })
  })
  async function send(op: string, args: object = {}) {
    child.stdin.write(JSON.stringify({ op, name: '雾中', ...args }) + '\n')
    const response = await lines.next()
    assert.ok(!response.done)
    return JSON.parse(response.value)
  }
  // .NET Framework 4.8 Process.StandardInput can prepend a UTF-8 BOM on Windows UTF-8 consoles.
  child.stdin.write('\uFEFF' + JSON.stringify({ op: 'list' }) + '\n')
  const first = await lines.next()
  assert.ok(!first.done)
  assert.deepEqual(JSON.parse(first.value).data.names, [])
  assert.deepEqual((await send('list')).data.names, [])
  const id = 'studio.mist'
  const { data } = await send('create', { template: 'pulse', packageId: id })
  const peer = new Workspace(root)
  const latest = await peer.apply(data.name, data.revision, [{ op: 'package', fields: { version: '1.2.0' } }], 'MCP')
  assert.match((await send('build', { revision: data.revision })).error, /修订/)
  const { revision } = (await send('open')).data
  assert.equal(revision, latest.revision)
  assert.match((await send('compile', { id, revision })).data.code, /onTrigger/)
  const built = (await send('build', { revision })).data
  assert.match((await send('import', { name: '路径', path: 'relative.event' })).error, /绝对路径/)
  await symlink(root, join(root, 'alias'), 'junction')
  const alias = join(root, 'alias', data.name, 'dist', data.name + '.event')
  assert.match((await send('import', { name: '路径', path: alias })).error, /链接目录/)
  const copy = (await send('import', { name: '副本', path: built.output })).data
  assert.equal(copy.project.manifest.version, '1.2.0')
  const result = await send('build', { name: copy.name, revision: copy.revision })
  assert.equal(result.data.contentSha256V1, built.contentSha256V1)
})
