import { build } from 'esbuild'
import { execFileSync } from 'node:child_process'
import { copyFile, mkdir, mkdtemp, readdir, readFile, rm } from 'node:fs/promises'
import { dirname, join, resolve } from 'node:path'

const toolsOnly = process.argv.includes('--tools-only')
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
const hostEnumsText = await readFile(resolve('../docs/host-enums.json'), 'utf8')
const hostEnums = JSON.parse(hostEnumsText)
if (hostEnums.format !== 'pev-host-enums-v1' || !hostEnums.enums || !hostEnums.source ||
    hostEnums.source.enumCount !== Object.keys(hostEnums.enums).length ||
    !Number.isInteger(hostEnums.source.assembliesScanned)) throw new Error('invalid docs/host-enums.json')
await build({
  define: {
    PEV_CONTRACT_TEXT: JSON.stringify(declarations.join('\n\n')),
    PEV_HOST_ENUMS_TEXT: JSON.stringify(hostEnumsText),
  },
  entryPoints: ['server/bridge.ts','server/mcp.ts'], outdir: server, bundle: true,
  target: 'node22.18', platform: 'node', format: 'esm', outExtension: { '.js': '.mjs' },
  banner: { js: "import { createRequire } from 'node:module'; const require = createRequire(import.meta.url);" },
  legalComments: 'external',
})
for (const [src, target] of [
  ['server/pack.py','studio/server/pack.py'], ['../tools/pack_event.py','tools/pack_event.py'],
]) await copyFile(src, join(root, target))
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
  await copyFile('../docs/host-enums.json', join(root, 'host-enums.json'))
  execFileSync(process.execPath, ['--import', 'tsx', '--test', 'tests/bridge.test.ts', 'tests/mcp.test.ts'], {
    stdio: 'inherit', env: { ...process.env, STUDIO_BRIDGE: join(server, 'bridge.mjs'), STUDIO_MCP: join(server, 'mcp.mjs') },
  })
} else {
  for (const [src, target] of [
  ['mod/Info.json','Info.json'], ['mod/bin/Release/net48/PEV.Studio.dll','PEV.Studio.dll'],
  ['../LICENSE','LICENSE'], ['README.md','README.md'], ['SHOWCASE.md','SHOWCASE.md'],
  ['../docs/AI-EVENT-SPEC.md','AI-EVENT-SPEC.md'],
  ['../docs/host-enums.json','host-enums.json'],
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
  execFileSync(process.platform === 'win32' ? 'python' : 'python3',
    [resolve('../tools/zip_dir_deterministic.py'), resolve('dist/PEV.Studio.zip'), root, 'PEV.Studio'],
    { stdio: 'inherit' })
  execFileSync(process.platform === 'win32' ? 'python' : 'python3', ['-c',
    "import sys, zipfile; z=zipfile.ZipFile(sys.argv[1]); names=z.namelist(); assert 'PEV.Studio/Info.json' in names and all(n.startswith('PEV.Studio/') for n in names), 'Studio ZIP root layout is wrong'; print('Studio ZIP layout OK:', len(names), 'entries')",
    resolve('dist/PEV.Studio.zip')], { stdio: 'inherit' })
  console.log('Built dist/PEV.Studio.zip from', root)
}
} finally {
  await rm(staging, { recursive: true, force: true })
}
