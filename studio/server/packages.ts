import { execFile } from 'node:child_process'
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { isAbsolute, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { promisify } from 'node:util'
import type { Project } from '../shared/model.js'

const execute = promisify(execFile)
const python = process.platform === 'win32' ? 'python' : 'python3'
const helper = fileURLToPath(new URL('./pack.py', import.meta.url))
const MiB = 1024 * 1024

/** Package paths always use '/', including on Windows. Match pack_event.norm_rel's UTF-16 limits. */
export function assertPath(name: string): void {
  if (typeof name !== 'string' || !name.trim() || name.length > 1024 || /[\\:*?"<>|\p{Cc}\p{Cs}]/u.test(name)) {
    throw new Error('Invalid package path')
  }
  const parts = name.split('/')
  if (parts.length > 64 || parts.some(part => !part || part.length > 255 || /[. ]$/.test(part) ||
    /^(?:con|prn|aux|nul|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³]) *(?:\.|$)/i.test(part))) {
    throw new Error('Unsafe package path: ' + name)
  }
}

type Result = { contentSha256V1: string; sha256?: string; size: number }
type Index = { manifest: string; sources: string[]; assets: string[] }

const parseManifest = (raw: string) => JSON.parse(raw.replace(/^\uFEFF/, ''))

// The saved copy is untrusted and may be stale after an edit or undo.
function manifestFile(project: Project) {
  const json = JSON.stringify(project.manifest)
  const original = project.originalManifest
  if (original) {
    assertPath(original.name)
    if (original.name.toLowerCase() !== 'manifest.json') throw new Error('Invalid manifest filename')
    if (typeof original.raw === 'string' && Buffer.byteLength(original.raw) <= 2 * MiB) {
      try {
        if (JSON.stringify(parseManifest(original.raw)) === json) return original
      } catch { /* Discard a malformed saved copy. */ }
    }
  }
  return { name: original?.name ?? 'manifest.json', raw: json }
}

async function temporary<T>(work: (dir: string) => Promise<T>): Promise<T> {
  const dir = await mkdtemp(join(tmpdir(), 'pev-studio-'))
  try {
    return await work(dir)
  } finally {
    await rm(dir, { recursive: true, force: true })
  }
}

async function run(dir: string, ...args: string[]): Promise<string> {
  try {
    const { stdout } = await execute(python, ['-I', '-B', '-X', 'utf8', helper, ...args], {
      cwd: dir, windowsHide: true, maxBuffer: 8 * MiB, timeout: 180_000,
    })
    return stdout
  } catch (error) {
    if (error instanceof Error && 'stderr' in error && error.stderr) throw new Error(String(error.stderr).trim())
    throw error
  }
}

// Exchange text as numbered UTF-8 files, never as user-controlled filenames or command arguments.
export async function unpack(bytes: Buffer, assetDir: string): Promise<Project> {
  if (bytes.length > 128 * MiB) throw new Error('Package archive exceeds 128 MiB')
  return temporary(async dir => {
    await writeFile(join(dir, 'package.event'), bytes)
    const index: Index = JSON.parse(await run(dir, 'unpack', resolve(assetDir)))
    const raw = await readFile(join(dir, 'manifest.json'), 'utf8')
    const manifest = parseManifest(raw)
    const sources = new Map<string, string>()
    for (const [i, name] of index.sources.entries()) {
      sources.set(name, await readFile(join(dir, String(i)), 'utf8'))
    }
    return {
      format: 1, manifest, originalManifest: { name: index.manifest, raw },
      graphs: {}, sources: Object.fromEntries(sources), assets: index.assets,
    }
  })
}

export async function pack(project: Project, assetDir: string, output: string, buildNative = false): Promise<Result> {
  if (!isAbsolute(output)) throw new Error('Package output must be an absolute path')
  const { sources, assets } = project
  const { name, raw } = manifestFile(project)
  const index: Index = { manifest: name, sources: Object.keys(sources), assets }
  if (index.sources.length + assets.length >= 4096) throw new Error('Package exceeds 4096 entries')
  let total = Buffer.byteLength(raw)
  if (total > 2 * MiB) throw new Error('Manifest exceeds 2 MiB')
  for (const name of assets) assertPath(name)
  for (const name of index.sources) {
    assertPath(name)
    const size = Buffer.byteLength(sources[name])
    total += size
    if (size > 64 * MiB || total > 128 * MiB) throw new Error('Package source size limit exceeded')
  }
  return temporary(async dir => {
    await writeFile(join(dir, 'index.json'), JSON.stringify(index))
    await writeFile(join(dir, 'manifest.json'), raw)
    for (const [i, name] of index.sources.entries()) {
      await writeFile(join(dir, String(i)), sources[name])
    }
    return JSON.parse(await run(dir, 'pack', resolve(assetDir), output, ...(buildNative === true ? ['--native'] : [])))
  })
}
