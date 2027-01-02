import assert from 'node:assert/strict'
import { execFileSync } from 'node:child_process'
import { mkdir, mkdtemp, readFile, readdir, rm, symlink, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { test, type TestContext } from 'node:test'
import { assertPath, pack, unpack } from '../server/packages.js'
import { withHostEnumFixture } from './host-enums-fixture.js'

const repo = join(import.meta.dirname, '../..')
const python = process.platform === 'win32' ? 'python' : 'python3'
const manifest = { schema: 2, id: 'test.example', version: '1', runtime: { tier: 'script', script: 'main.js' } }
type Entry = [string, string | Buffer, number?]
const script: Entry[] = [['manifest.json', JSON.stringify(manifest)], ['main.js', 'throw Error("never run")']]

async function workspace(t: TestContext) {
  const root = await mkdtemp(join(tmpdir(), 'studio-test-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  const assets = join(root, 'files')
  await mkdir(assets)
  return { root, assets, output: join(root, 'dist', 'test.event') }
}

// Create and inspect independent ZIP fixtures, without using Studio's own pack/unpack to verify itself.
function archive(entries: Entry[]) {
  const input = JSON.stringify(entries.map(([name, data, mode]) => [name, Buffer.from(data).toString('base64'), mode]))
  return execFileSync(python, ['-I', '-B', '-X', 'utf8', '-c',
    'import io, sys, json, zipfile, base64\n' +
    'buf = io.BytesIO()\n' +
    'with zipfile.ZipFile(buf, "w") as z:\n' +
    ' for name,data,mode in json.load(sys.stdin):\n' +
    '  info = zipfile.ZipInfo(name)\n' +
    '  if mode: info.external_attr = mode << 16\n' +
    '  z.writestr(info,base64.b64decode(data))\n' +
    'sys.stdout.buffer.write(buf.getvalue())'], { input })
}

function contents(input: Buffer) {
  return JSON.parse(execFileSync(python, ['-I', '-B', '-c',
    'import sys, io, zipfile, json, hashlib\n' +
    'with zipfile.ZipFile(io.BytesIO(sys.stdin.buffer.read())) as z:\n' +
    ' print(json.dumps(sorted((n, hashlib.sha256(z.read(n)).hexdigest()) for n in z.namelist())))'],
  { input, encoding: 'utf8' }))
}

test('native and content hashes match the shared ABI vector', async t => {
  const { assets, output } = await workspace(t)
  const vector = JSON.parse(await readFile(join(repo, 'tools/abi/package-vector.json'), 'utf8'))
  const entries = Object.entries<string>(vector.entriesBase64)
  const project = await unpack(archive(entries.map(([n, b]) => [n, Buffer.from(b, 'base64')])), assets)
  const result = await pack(project, assets, output)
  assert.equal(result.contentSha256V1, vector.contentSha256V1)
  assert.equal(result.sha256, vector.sha256)
})

test('retains raw and generated scripts, shaders, C# and opaque entries without running them', async t => {
  const { assets, output, root } = await workspace(t)
  const raw = '\uFEFF' + JSON.stringify({ ...manifest, unknown: { setting: 1 } }, null, 4) + '\r\n'
  const bytes = archive([
    ['MANIFEST.JSON', raw], script[1], ['shaders/a.shader', '\uFEFF颜色\r\n'], ['src/Mod.cs', '#error do not build'],
    ['bin/obj/unknown.dat', Buffer.from([0, 255, 128])], ['Module.csproj', '<invalid>'], ['bad.js', Buffer.from([255])],
  ])
  const project = structuredClone(await unpack(bytes, assets))
  assert.deepEqual(project.originalManifest, { name: 'MANIFEST.JSON', raw })
  assert.deepEqual(project.sources, {
    'main.js': script[1][1], 'shaders/a.shader': '\uFEFF颜色\r\n', 'src/Mod.cs': '#error do not build',
  })
  assert.deepEqual(project.assets, ['bin/obj/unknown.dat', 'Module.csproj', 'bad.js'])
  await pack(project, assets, output, true) // Script tier never needs a compiler.
  assert.deepEqual(contents(await readFile(output)), contents(bytes))

  project.manifest.unknown.setting = 2
  project.sources['script/generated.js'] = '// generated'
  await pack(project, assets, output)
  const saved = await unpack(await readFile(output), join(root, 'edited'))
  assert.equal(saved.originalManifest?.name, 'MANIFEST.JSON')
  assert.deepEqual(saved.manifest, project.manifest)
  assert.deepEqual(saved.sources, project.sources)
  assert.notEqual(saved.originalManifest?.raw, raw)
})

test('failed validation, unsafe paths and file collisions leave the previous export intact', async t => {
  const { assets, output } = await workspace(t)
  const project = await unpack(archive(script), assets)
  await pack(project, assets, output)
  const original = await readFile(output)
  await assert.rejects(pack({ ...project, sources: {} }, assets, output), /missing runtime.script/)
  await assert.rejects(pack({ ...project, assets: ['MAIN.js'] }, assets, output), /duplicate/)
  await assert.rejects(pack({ ...project, assets: ['../other'] }, assets, output), /path/i)
  await assert.rejects(pack({ ...project, originalManifest: { name: '../manifest.json', raw: '{}' } }, assets, output), /path/i)
  project.manifest.params = [{ name: 'floor', type: 'Int' }]
  await assert.rejects(pack(project, assets, output), /reserved/)
  assert.deepEqual(await readFile(output), original)
})

test('native C# is inert unless explicitly requested and the assembly name is safe', async t => {
  const { assets, output } = await workspace(t)
  const runtime = { tier: 'native', assembly: 'runtime/$(Property).dll', entryType: 'Test.Entry' }
  const project = await unpack(archive([
    ['manifest.json', JSON.stringify({ ...manifest, runtime })], [runtime.assembly, 'existing'], ['test.cs', '#error do not build'],
  ]), assets)
  const result = await pack(project, assets, output)
  assert.match(result.sha256!, /^[0-9A-F]{64}$/)
  await assert.rejects(pack(project, assets, output, true), /invalid native assembly name/)
  assert.equal(await readFile(join(assets, runtime.assembly), 'utf8'), 'existing')
})

test('upload paths follow portable package limits', () => {
  for (const path of ['assets/图.png', 'lib/use.js', 'a/'.repeat(63) + 'b', '👋'.repeat(127)]) assertPath(path)
  for (const path of ['', '/root', '../x', './x', 'a//b', 'C:x', 'a\\b', 'a/../b', 'a/', 'a./b', 'a /b',
    'a\0b', 'name:stream', 'b/AuX.txt', 'COM¹', 'lpt9 .bin', 'CONOUT$', 'NUL', '|', 'x'.repeat(256),
    'a/'.repeat(64) + 'b', ('a'.repeat(255) + '/').repeat(4) + 'b', '👋'.repeat(128)]) {
    assert.throws(() => assertPath(path), /path/i, path)
  }
})

test('invalid archive entries are rejected before any file can escape or overwrite another', async t => {
  const { assets, root } = await workspace(t)
  const outside = join(root, 'sentinel')
  await writeFile(outside, 'unchanged')
  const invalid: Entry[] = [
    ['../sentinel', 'bad'], ['assets/../../new', 'bad'], ['C:/outside', 'bad'], ['NUL.png', 'bad'],
    ['SAFE.dat', 'collision'], ['MANIFEST.JSON', '{}'], ['safe.dat/inside', 'path conflict'],
    ['link', '../sentinel', 0o120777],
  ]
  for (const entry of invalid) {
    const zip = archive([...script, ['safe.dat', 'ok'], entry])
    await assert.rejects(unpack(zip, assets), /path|duplicate|directory|linked/i, entry[0])
    assert.deepEqual(await readdir(assets), [])
  }
  assert.equal(await readFile(outside, 'utf8'), 'unchanged')
  assert.deepEqual((await readdir(root)).sort(), ['files', 'sentinel'])
})

test('rejects oversized ZIP metadata, corrupt data, and duplicate manifest properties', async t => {
  const { assets } = await workspace(t)
  const zip = archive([...script, ['first.bin', 'unchanged'], ['last.bin', 'data-to-corrupt']])
  const tooMany = Buffer.from(zip)
  tooMany.writeUInt16LE(4097, tooMany.length - 12)
  await assert.rejects(unpack(tooMany, assets), /ZIP directory/)
  const tooLarge = Buffer.from(zip)
  tooLarge.writeUInt32LE(64 * 1024 * 1024 + 1, tooLarge.lastIndexOf('PK\x01\x02') + 24)
  await assert.rejects(unpack(tooLarge, assets), /expansion limit/)
  const mismatch = Buffer.from(zip)
  mismatch.writeUInt32LE(1, mismatch.lastIndexOf('PK\x01\x02') + 24)
  await assert.rejects(unpack(mismatch, assets), /entry length/)
  zip[zip.indexOf('data-to-corrupt')] ^= 1
  await assert.rejects(unpack(zip, assets), /CRC/)
  const duplicate = archive([['manifest.json', '{"schema":2,' + JSON.stringify(manifest).slice(1)], script[1]])
  await assert.rejects(unpack(duplicate, assets), /duplicate JSON/)
  assert.deepEqual(await readdir(assets), [])
})

test('refuses a nonempty destination or a linked asset directory on import or export', async t => {
  const { assets, root, output } = await workspace(t)
  const bytes = archive([...script, ['file', 'new']])
  await writeFile(join(assets, 'file'), 'existing')
  await assert.rejects(unpack(bytes, assets), /empty/)
  assert.equal(await readFile(join(assets, 'file'), 'utf8'), 'existing')
  const outside = join(root, 'outside')
  await mkdir(outside)
  const link = join(assets, 'link')
  await symlink(outside, link, 'junction')
  await assert.rejects(unpack(bytes, link), /linked/)
  assert.deepEqual(await readdir(outside), [])
  await writeFile(join(outside, 'private'), 'outside')
  await assert.rejects(pack({
    format: 1, manifest, graphs: {}, sources: { 'main.js': '' }, assets: ['link/private'],
  }, assets, output), /linked/)
})

test('explicit hybrid build compiles only C# in a generated net48 project', {
  skip: !process.env.ADOFAI_GAME_DIR && 'requires ADOFAI_GAME_DIR and net48 tooling',
}, async t => {
  const { assets, output, root } = await workspace(t)
  const runtime = { ...manifest.runtime, tier: 'hybrid', assembly: 'runtime/Test.Module.dll', entryType: 'Example' }
  const sources = {
    'main.js': 'throw Error("do not run")',
    'mod/source;$(Name).cs': 'public sealed class Example { public PEV.Contracts.Lifecycle.IPevEventModule Module; public UnityEngine.GameObject Object; }',
  }
  const extra = ['Module.csproj', 'Directory.Build.props', 'Directory.Build.targets', 'global.json', 'MSBuild.rsp']
  for (const name of extra) await writeFile(join(assets, name), 'not a valid build file')
  const project = { format: 1 as const, manifest: { ...manifest, runtime }, sources, graphs: {}, assets: extra }
  await assert.rejects(pack(project, assets, output), /missing runtime.assembly/)
  const built = await pack(project, assets, output, true)
  assert.match(built.sha256!, /^[0-9A-F]{64}$/)
  const dest = join(root, 'reloaded')
  const saved = await unpack(await readFile(output), dest)
  assert.deepEqual(saved.sources, sources)
  assert.deepEqual(saved.assets.sort(), [...extra, runtime.assembly].sort())
  assert.equal((await readFile(join(dest, runtime.assembly))).toString('ascii', 0, 2), 'MZ')
  assert.deepEqual((await readdir(assets)).sort(), extra.sort())
})

test('all seven official packages retain every file byte across workspace save, clone and export', async t => {
  await withHostEnumFixture(async () => {
    const dir = join(repo, 'template-events')
    const names = (await readdir(dir)).filter(n => n.endsWith('.event'))
    assert.equal(names.length, 7)
    for (const name of names) {
      await t.test(name, async t => {
        const { assets, output } = await workspace(t)
        const bytes = await readFile(join(dir, name))
        const project = await unpack(bytes, assets)
        assert.equal(project.format, 1)
        assert.deepEqual(project.graphs, {})
        const runtime = project.manifest.runtime
        if (runtime.tier === 'script') assert.ok(project.sources[runtime.script])
        else assert.ok(project.assets.includes(runtime.assembly))
        const result = await pack(structuredClone(JSON.parse(JSON.stringify(project))), assets, output)
        const built = await readFile(output)
        assert.equal(result.size, built.length)
        assert.match(result.contentSha256V1, /^[0-9A-F]{64}$/)
        if (runtime.tier === 'script') assert.equal(result.sha256, undefined)
        else assert.match(result.sha256!, /^[0-9A-F]{64}$/)
        assert.deepEqual(contents(built), contents(bytes))
      })
    }
  })
})
