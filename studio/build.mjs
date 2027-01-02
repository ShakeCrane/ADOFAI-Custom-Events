import { build } from 'esbuild'
import { execFileSync } from 'node:child_process'
import { copyFile, mkdir, mkdtemp, readdir, readFile, rm } from 'node:fs/promises'
import { dirname, join, resolve } from 'node:path'

const toolsOnly = process.argv.includes('--tools-only')
// Optional explicit local catalog for a developer self-check only. It is never read,
// embedded, or copied into any bundle or ZIP; runtime validation reads
// PEV_HOST_ENUMS_PATH itself. Real catalogs are generated locally outside the repo.
function explicitHostEnumsPath() {
  const inline = process.argv.find(arg => arg.startsWith('--host-enums='))
  if (inline) {
    const value = inline.slice('--host-enums='.length).trim()
    if (!value) throw new Error('--host-enums requires an explicit local JSON path')
    return resolve(value)
  }
  const index = process.argv.indexOf('--host-enums')
  if (index < 0) return undefined
  const value = (process.argv[index + 1] ?? '').trim()
  if (!value || value.startsWith('--')) throw new Error('--host-enums requires an explicit local JSON path')
  return resolve(value)
}
const localHostEnumsArgument = explicitHostEnumsPath()

// Game/Unity-derived host enum data must never be embedded or shipped in Studio.
const embeddedHostEnums = /PEV_HOST_ENUMS_TEXT|\\?"format\\?"\s*:\s*\\?"pev-host-enums-v1\\?"/i
async function assertNoHostEnums(dir) {
  async function walk(current) {
    for (const entry of await readdir(current, { withFileTypes: true })) {
      const path = join(current, entry.name)
      if (entry.isDirectory()) {
        await walk(path)
        continue
      }
      if (!entry.isFile()) continue
      const name = entry.name.toLowerCase()
      if (name === 'host-enums.json') throw new Error(`forbidden host enum catalog in Studio staging: ${path}`)
      const text = (await readFile(path)).toString('latin1')
      if (embeddedHostEnums.test(text)) throw new Error(`embedded host enum data or marker in Studio staging: ${path}`)
      if (/\.[cm]?js$/.test(name) && text.includes('host-enums.json')) {
        throw new Error(`bundle references shipped host-enums.json: ${path}`)
      }
    }
  }
  await walk(dir)
}

if (!toolsOnly) execFileSync('dotnet', ['build', 'mod/PEV.Studio.csproj', '-c', 'Release', '--nologo'], { stdio: 'inherit' })
await mkdir('dist', { recursive: true })
const staging = await mkdtemp(resolve('dist', 'build-'))
const root = join(staging, 'PEV.Studio')
try {
const server = join(root, 'studio/server')
for (const dir of [server, join(root, 'tools'), join(root, 'template-events')]) await mkdir(dir, { recursive: true })
const contracts = (await readdir('../src/PEV.Contracts', { recursive: true }))
  .filter(path => /^[^/\\]+[/\\][^/\\]+Contracts\.cs$/.test(path)).sort()
const declarations = await Promise.all(contracts.map(async path =>
  (await readFile(join('../src/PEV.Contracts', path), 'utf8')).trim().replace(/\r\n/g, '\n')))
await build({
  define: {
    PEV_CONTRACT_TEXT: JSON.stringify(declarations.join('\n\n')),
  },
  entryPoints: ['server/bridge.ts','server/mcp.ts'], outdir: server, bundle: true,
  target: 'node22.18', platform: 'node', format: 'esm', outExtension: { '.js': '.mjs' },
  banner: { js: "import { createRequire } from 'node:module'; const require = createRequire(import.meta.url);" },
  legalComments: 'external',
})
for (const [src, target] of [
  ['server/pack.py','studio/server/pack.py'], ['../tools/pack_event.py','tools/pack_event.py'],
  ['../tools/HostEnumCatalog/HostEnumCatalog.csproj','tools/HostEnumCatalog/HostEnumCatalog.csproj'],
  ['../tools/HostEnumCatalog/Program.cs','tools/HostEnumCatalog/Program.cs'],
]) {
  const dest = join(root, target)
  await mkdir(dirname(dest), { recursive: true })
  await copyFile(src, dest)
}
for (const file of await readdir('../template-events')) {
  if (file.endsWith('.event')) await copyFile('../template-events/' + file, join(root, 'template-events', file))
}
await mkdir(join(root, 'THIRD-PARTY-NOTICES'), { recursive: true })
// Explicit allowlist: gitignored stray files (logs, keys) in docs/third-party must
// never be swept into the shipped Studio ZIP.
const noticeAllowlist = ['Acornima-LICENSE.txt', 'Jint-LICENSE.txt', 'README.md']
for (const file of noticeAllowlist) {
  await copyFile('../docs/third-party/' + file, join(root, 'THIRD-PARTY-NOTICES', file))
}
execFileSync(process.platform === 'win32' ? 'python' : 'python3',
  [resolve('../tools/collect_npm_licenses.py'), process.cwd(), join(root, 'THIRD-PARTY-NOTICES', 'npm')],
  { stdio: 'inherit' })
if (toolsOnly) {
  await assertNoHostEnums(root)
  const testEnv = { ...process.env, STUDIO_BRIDGE: join(server, 'bridge.mjs'), STUDIO_MCP: join(server, 'mcp.mjs') }
  if (localHostEnumsArgument) testEnv.PEV_HOST_ENUMS_PATH = localHostEnumsArgument
  execFileSync(process.execPath, ['--import', 'tsx', '--test', 'tests/bridge.test.ts', 'tests/mcp.test.ts'], {
    stdio: 'inherit', env: testEnv,
  })
} else {
  for (const [src, target] of [
  ['mod/Info.json','Info.json'], ['mod/bin/Release/net48/PEV.Studio.dll','PEV.Studio.dll'],
  ['../LICENSE','LICENSE'], ['README.md','README.md'], ['SHOWCASE.md','SHOWCASE.md'],
  ['../docs/AI-EVENT-SPEC.md','AI-EVENT-SPEC.md'],
]) await copyFile(src, join(root, target))
  const skillFiles = [
    'README.md', 'pev-event-creator/SKILL.md', 'pev-event-creator/INSTALL.md',
    'pev-event-creator/scripts/install.py', 'pev-event-creator/references/core-rules.md',
    'pev-event-creator/references/localization.md', 'pev-event-creator/references/mcp-workflow.md',
    'pev-event-creator/references/review-checklist.md', 'pev-event-creator/references/script-and-native.md',
  ]
  for (const file of skillFiles) {
    const target = join(root, 'skills', file)
    await mkdir(dirname(target), { recursive: true })
    await copyFile(resolve('../skills', file), target)
  }
  await assertNoHostEnums(root)
  execFileSync(process.platform === 'win32' ? 'python' : 'python3',
    [resolve('../tools/zip_dir_deterministic.py'), resolve('dist/PEV.Studio.zip'), root, 'PEV.Studio'],
    { stdio: 'inherit' })
  const zipCheck = [
    "import re, sys, zipfile",
    "z = zipfile.ZipFile(sys.argv[1])",
    "names = z.namelist()",
    "assert 'PEV.Studio/Info.json' in names and all(n.startswith('PEV.Studio/') for n in names), 'Studio ZIP root layout is wrong'",
    "assert not any(n.endswith('/') for n in names), 'Studio ZIP contains directory entries'",
    "bad = [n for n in names if n.rsplit('/', 1)[-1].lower() == 'host-enums.json']",
    "assert not bad, 'Studio ZIP contains host-enums.json: ' + repr(bad)",
    "marker = re.compile(rb'PEV_HOST_ENUMS_TEXT|\\\\?\"format\\\\?\"\\s*:\\s*\\\\?\"pev-host-enums-v1\\\\?\"')",
    "hits = [n for n in names if marker.search(z.read(n))]",
    "assert not hits, 'Studio ZIP embeds host-enums data or marker: ' + repr(hits)",
    "code = [n for n in names if n.endswith(('.mjs', '.js', '.cjs')) and b'host-enums.json' in z.read(n)]",
    "assert not code, 'Studio ZIP bundle references host-enums.json: ' + repr(code)",
    "print('Studio ZIP layout OK (no host-enums data):', len(names), 'entries')",
  ].join('\n')
  execFileSync(process.platform === 'win32' ? 'python' : 'python3', ['-c', zipCheck, resolve('dist/PEV.Studio.zip')], { stdio: 'inherit' })
  console.log('Built dist/PEV.Studio.zip from', root)
}
} finally {
  await rm(staging, { recursive: true, force: true })
}
