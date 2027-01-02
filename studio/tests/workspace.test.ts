import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { mkdtemp, readFile, rm, symlink } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { test, type TestContext } from 'node:test'
import { Conflict, Workspace } from '../server/workspace.js'
import { compileGraph } from '../shared/graph.js'
import { eventsOf } from '../shared/model.js'
import { withHostEnumFixture } from './host-enums-fixture.js'

async function workspace(t: TestContext) {
  const root = await mkdtemp(join(tmpdir(), 'pev-workspace-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  return new Workspace(root)
}

test('assets remain immutable across removal, re-add, undo and directory links', async t => {
  const ws = await workspace(t)
  const { name, revision } = await ws.create('Assets', 'studio.assets', 'blank')
  const path = 'img/example.png'
  const bytes = Buffer.from('original')
  const first = await ws.addAsset(name, revision, path, bytes, 'A')
  const removed = await ws.apply(name, first.revision, [{ op: 'removeFile', path }], 'A')
  await assert.rejects(ws.addAsset(name, removed.revision, path, Buffer.from('changed'), 'A'), /历史修订/)
  await symlink(ws.root, join(ws.root, name, 'files', 'linked'), 'junction')
  await assert.rejects(ws.addAsset(name, removed.revision, 'linked/output', bytes, 'A'), /子目录/)
  const restored = await ws.addAsset(name, removed.revision, path, bytes, 'A')
  assert.equal(restored.revision, first.revision)
  assert.deepEqual((await ws.history(name, restored.revision, 'undo', 'A')).project.assets, [])
})

test('concurrent writers to one source commit exactly one edit and one history entry', async t => {
  const a = await workspace(t)
  const b = new Workspace(a.root)
  const { name, revision } = await a.create('Race', 'test.race', 'blank')
  const path = 'script/shared.js'
  const base = await a.apply(name, revision, [{ op: 'source', path, text: '// original' }], 'setup')
  const peer = await b.open(name)
  assert.equal(peer.revision, base.revision)

  const results = await Promise.allSettled([
    a.apply(name, base.revision, [{ op: 'source', path, text: '// left' }], 'Alice'),
    b.apply(name, peer.revision, [{ op: 'source', path, text: '// right' }], 'Bob'),
  ])
  const winner = results.find(r => r.status === 'fulfilled')
  const loser = results.find(r => r.status === 'rejected')
  assert.ok(winner)
  assert.ok(loser?.reason instanceof Conflict)
  const saved = await b.open(name)
  assert.deepEqual(saved, winner.value)
  const left = winner === results[0]
  assert.equal(saved.author, left ? 'Alice' : 'Bob')
  assert.equal(saved.project.sources[path], left ? '// left' : '// right')
  assert.equal((await a.history(name, saved.revision, 'undo', 'Alice')).revision, base.revision)
})

test('a diagnostic preview preserves both history branches; only a committed edit discards redo', async t => {
  const a = await workspace(t)
  const { name, revision } = await a.create('History', 'test.history', 'blank')
  const id = 'test.second'
  const first = await a.apply(name, revision, [{ op: 'addEvent', id, template: 'shake' }], 'Alice')
  const second = await a.apply(name, first.revision, [
    { op: 'parameter', id, name: 'speed', fields: { default: 10 } },
    { op: 'parameter', id, name: 'strength', fields: { default: 1 } },
  ], 'Alice')
  const b = new Workspace(a.root)
  const middle = await b.history(name, second.revision, 'undo', 'Bob')
  assert.equal(middle.revision, first.revision)
  assert.ok(middle.undo && middle.redo)

  const path = 'script/draft.js'
  const preview = await a.apply(name, middle.revision, [{ op: 'source', path, text: 'const =' }], 'Alice', true)
  assert.equal(preview.revision, middle.revision)
  assert.equal(preview.project.sources[path], 'const =')
  assert.ok(preview.diagnostics.some(d => d.code === 'JS_SYNTAX' && d.path === path))
  assert.deepEqual(await b.open(name), middle)
  const restored = await b.history(name, middle.revision, 'redo', 'Bob')
  assert.deepEqual(restored.project, second.project)
  assert.equal(restored.revision, second.revision)

  const back = await a.history(name, restored.revision, 'undo', 'Alice')
  const branch = await b.apply(name, back.revision, [{ op: 'source', path, text: '// valid' }], 'Bob')
  assert.equal(branch.redo, false)
  await assert.rejects(a.history(name, branch.revision, 'redo', 'Alice'))
  const previous = await a.history(name, branch.revision, 'undo', 'Alice')
  assert.equal(previous.revision, first.revision)
  const start = await b.history(name, previous.revision, 'undo', 'Bob')
  assert.equal(start.revision, revision)
  assert.equal(start.undo, false)
})

test('parameter rename updates graph and condition references only within its event', async t => {
  const ws = await workspace(t)
  const id = 'test.pulse', other = 'test.sibling'
  const { name, revision } = await ws.create('Rename', id, 'pulse')
  const before = await ws.apply(name, revision, [
    { op: 'addEvent', id: other, template: 'pulse' },
    { op: 'parameter', id: other, name: 'opacity', fields: { showIf: ['size', 0.2] } },
    { op: 'parameter', id, name: 'mode', fields: { type: 'String', default: 'size' } },
    { op: 'parameter', id, name: 'opacity', fields: { showIf: ['mode', 'size', 'size', 0.2] } },
    { op: 'parameter', id, name: 'cycles', fields: { hideIf: ['size', 0.1] } },
  ], 'Alice')
  const { project, diagnostics } = await ws.apply(name, before.revision, [
    { op: 'parameter', id, name: 'size', fields: { name: 'radius' } },
  ], 'Bob')
  assert.deepEqual(diagnostics, [])
  const [event, sibling] = eventsOf(project)
  const [original, untouched] = eventsOf(before.project)
  const params = Object.fromEntries(event.params.map(p => [p.name, p]))
  assert.equal(params.size, undefined)
  assert.deepEqual(params.radius, { ...original.params.find(p => p.name === 'size'), name: 'radius' })
  assert.deepEqual(params.opacity.showIf, ['mode', 'size', 'radius', 0.2])
  assert.deepEqual(params.cycles.hideIf, ['radius', 0.1])
  assert.equal(project.graphs[id].nodes.find(n => n.id === 'size')?.inputs.name, 'radius')
  assert.deepEqual(sibling, untouched)
  assert.deepEqual(project.graphs[other], before.project.graphs[other])
})

test('detaching one event persists its script; build materializes the sibling only in the export', async t => {
  const ws = await workspace(t)
  const id = 'test.pulse', other = 'test.shake'
  const { name, revision } = await ws.create('Mixed', id, 'pulse')
  const { project, revision: both } = await ws.apply(name, revision, [
    { op: 'addEvent', id: other, template: 'shake' },
    { op: 'source', path: 'script/main.js', text: '// package default' },
    { op: 'source', path: 'script/event-2.js', text: '// existing helper' },
  ], 'Alice')
  const [pulse, shake] = eventsOf(project)
  const detached = await ws.apply(name, both, [{ op: 'graph', id: other, graph: null }], 'Alice')
  const path = eventsOf(detached.project)[1].script
  const generated = compileGraph(project.graphs[other], shake)
  assert.ok(!Object.hasOwn(project.sources, path))
  assert.deepEqual(detached.project.graphs, { [id]: project.graphs[id] })
  assert.deepEqual(detached.project.sources, { ...project.sources, [path]: generated })

  const text = generated + '\n// handwritten adjustment'
  const edited = await ws.apply(name, detached.revision, [{ op: 'source', path, text }], 'Bob')
  const { output } = await ws.build(name, edited.revision)
  assert.deepEqual(await ws.open(name), edited)
  const { project: exported } = await ws.importPackage('Export', await readFile(output))
  const [live, manual] = eventsOf(exported)
  assert.equal(manual.script, path)
  assert.ok(!Object.hasOwn(edited.project.sources, live.script))
  assert.equal(exported.manifest.runtime.script, 'script/main.js')
  assert.deepEqual(exported.sources, {
    ...project.sources, [path]: text, [live.script]: compileGraph(project.graphs[id], pulse),
  })
})

// Read the actual ZIP entries independently of Studio's importer and packer.
function fingerprints(input: Buffer) {
  const python = process.platform === 'win32' ? 'python' : 'python3'
  return JSON.parse(execFileSync(python, ['-I', '-B', '-c', `
import hashlib, io, json, sys, zipfile
with zipfile.ZipFile(io.BytesIO(sys.stdin.buffer.read())) as archive:
    files = [n for n in archive.namelist() if not n.endswith('/')]
    content = hashlib.sha256()
    for name in sorted(files, key=lambda n: n.encode('utf-16-be')):
        for data in (name.encode(), archive.read(name)):
            content.update(len(data).to_bytes(4, 'little'))
            content.update(data)
    dlls = [n for n in files if n.lower().startswith('runtime/') and n.lower().endswith('.dll')]
    native = hashlib.sha256()
    for name in sorted(dlls, key=str.upper):
        native.update(name.lower().encode() + bytes(1))
        native.update(archive.read(name))
    print(json.dumps(dict(contentSha256V1=content.hexdigest().upper(),
                          sha256=native.hexdigest().upper() if dlls else None)))
`], { input, encoding: 'utf8' }))
}

for (const name of ['BlackHole', 'CameraWarp', 'ColorGrading', 'NoiseField', 'Pulse', 'ScreenShake', 'Video']) {
  test(name + ': a fresh workspace rebuilds the imported package with its original fingerprints', async t => {
    // CameraWarp declares Enum:Ease; import/build shell out to pack.py, which reads the
    // explicit local catalog path from PEV_HOST_ENUMS_PATH.
    await withHostEnumFixture(async () => {
      const ws = await workspace(t)
      const bytes = await readFile(join(import.meta.dirname, '../../template-events', name + '.event'))
      const expected = fingerprints(bytes)
      const imported = await ws.importPackage(name, bytes)
      const reopened = new Workspace(ws.root)
      const saved = await reopened.open(name)
      assert.equal(saved.revision, imported.revision)
      assert.deepEqual(saved.project, imported.project)
      const { output, contentSha256V1, sha256 } = await reopened.build(name, saved.revision)
      assert.deepEqual({ contentSha256V1, sha256: sha256 ?? null }, expected)
      assert.deepEqual(fingerprints(await readFile(output)), expected)
    })
  })
}

test('project aliases and linked history cannot bypass workspace boundaries', async t => {
  const { link } = await import('node:fs/promises')
  const ws = await workspace(t)
  const { name } = await ws.create('Original', 'test.links', 'blank')
  const dir = join(ws.root, name)
  await symlink(dir, join(ws.root, 'Alias'), 'junction')
  await assert.rejects(ws.revision('Alias'), /目录/)
  await symlink(ws.root, join(dir, '.studio'), 'junction')
  await assert.rejects(ws.open(name), /目录/)
  await link(join(dir, 'project.pevproj'), join(ws.root, 'alias.txt'))
  await assert.rejects(ws.revision(name), /链接/)
})

test('interruption before document rename preserves the previous undo stack', async t => {
  const { writeFile } = await import('node:fs/promises')
  const ws = await workspace(t)
  const { name, revision } = await ws.create('Interrupted', 'test.history', 'blank')
  const edit = (rev: string, text: string) => ws.apply(name, rev, [{ op: 'source', path: 'a.js', text }], 'test')
  const first = await edit(revision, '// a')
  const path = join(ws.root, name, 'project.pevproj')
  const raw = await readFile(path)
  await edit(first.revision, '// b')
  await writeFile(path, raw)
  assert.equal((await ws.history(name, first.revision, 'undo', 'test')).revision, revision)
})
