import { createHash, randomUUID } from 'node:crypto'
import { homedir } from 'node:os'
import { mkdir, mkdtemp, readFile, readdir, rename, rm, writeFile, lstat } from 'node:fs/promises'
import { join, resolve } from 'node:path'
import { Script } from 'node:vm'
import lockfile from 'proper-lockfile'
import { applyChanges, changeSchema, materialize, newProject, type Change } from '../shared/commands.js'
import { eventsOf, type Project, type Snapshot, type Template } from '../shared/model.js'
import { graphDiagnostics } from '../shared/graph.js'
import { lintScript } from '../shared/script-check.js'
import { validate } from '../shared/validate.js'
import { assertPath, pack, unpack } from './packages.js'

const file = 'project.pevproj'
const digest = (raw: string) => createHash('sha256').update(raw).digest('hex')
const serialize = (value: unknown) => JSON.stringify(value, null, 2) + '\n'
type Journal = { head: string; author: string; undo: string[]; redo: string[] }

async function folder(parent: string, ...parts: string[]) {
  let dir = parent
  for (const part of parts) {
    dir = join(dir, part)
    try { await mkdir(dir) }
    catch (e) { if ((e as NodeJS.ErrnoException).code !== 'EEXIST') throw e }
    if (!(await lstat(dir)).isDirectory()) throw Error('工程子目录不能是链接或文件：' + part)
  }
  return dir
}

export class Conflict extends Error {
  constructor() { super('工程已有新修订，请重新读取后再提交修改。') }
}

async function atomicWrite(path: string, body: string) {
  const temp = path + '.' + randomUUID()
  await writeFile(temp, body, { flag: 'wx' })
  try { await rename(temp, path) }
  finally { await rm(temp, { force: true }) }
}

async function regularText(path: string) {
  const info = await lstat(path)
  if (!info.isFile() || info.nlink !== 1) throw Error('工程文件不能是链接或特殊文件')
  return readFile(path, 'utf8')
}

async function projectDirectory(dir: string) {
  if (!(await lstat(dir)).isDirectory()) throw Error('无效的工程目录')
}

function inspect(project: Project) {
  const events = eventsOf(project)
  if (project.format !== 1 || !Array.isArray(events) || events.some(e => typeof e?.id !== 'string' ||
      (e.params != null && (!Array.isArray(e.params) || e.params.some(p => !p || typeof p.name !== 'string'))))) {
    throw Error('工程结构错误，请检查事件 ID 和参数列表')
  }
  for (const path of [...Object.keys(project.sources), ...project.assets]) assertPath(path)
  const diagnostics = validate(project)
  for (const [id, graph] of Object.entries(project.graphs)) {
    const event = events.find(e => e.id === id)
    if (!event) throw Error('找不到行为图所属事件：' + id + '。请通过事件属性修改 ID。')
    diagnostics.push(...graphDiagnostics(graph, event))
    if (project.manifest.runtime?.tier === 'native') {
      diagnostics.push({ severity: 'error', code: 'GRAPH_NATIVE', path: '/runtime/tier', message: '行为图需要脚本或混合运行时' })
    }
  }
  for (const [path, text] of Object.entries(project.sources)) {
    if (!/\.js$/i.test(path)) continue
    try {
      new Script(text, { filename: path }) // Parse only; never run imported scripts.
      diagnostics.push(...lintScript(path, text))
    } catch (e) {
      diagnostics.push({ severity: 'error', path, code: 'JS_SYNTAX', message: String(e) })
    }
  }
  return diagnostics
}

export class Workspace {
  readonly root: string
  constructor(root = process.env.PEV_STUDIO_HOME || join(homedir(), 'PEV-Studio')) {
    this.root = resolve(root)
  }

  private dir(name: string) {
    if (!/^[\p{L}\p{N}_-][\p{L}\p{N}_. -]{0,89}$/u.test(name)) throw Error('工程名称只能包含文字、数字、空格、点、短横线和下划线')
    assertPath(name)
    return join(this.root, name)
  }

  async list() {
    await mkdir(this.root, { recursive: true })
    const dirs = await readdir(this.root, { withFileTypes: true })
    return dirs.filter(d => d.isDirectory() && !d.name.startsWith('.')).map(d => d.name).sort()
  }

  private async initialize(name: string, create: (assets: string) => Promise<Project>) {
    const path = this.dir(name)
    await mkdir(this.root, { recursive: true })
    if (await lstat(path).catch(() => null)) throw Error('该工程名已使用，请换一个名称')
    const dir = await mkdtemp(join(this.root, '.new-'))
    try {
      const assets = join(dir, 'files')
      await mkdir(assets)
      const project = await create(assets)
      inspect(project)
      await writeFile(join(dir, file), serialize(project))
      await rename(dir, path)
    } finally { await rm(dir, { force: true, recursive: true }) }
    return this.open(name)
  }

  create(name: string, packageId: string, template: Template) {
    return this.initialize(name, async () => newProject(packageId, template))
  }
  importPackage(name: string, bytes: Buffer) {
    return this.initialize(name, dir => unpack(bytes, dir))
  }

  private async journal(dir: string, head: string): Promise<Journal> {
    let saved: string | undefined
    try {
      const local = join(dir, '.studio')
      await projectDirectory(local)
      saved = await regularText(join(local, 'history.json'))
    } catch (e) {
      if ((e as NodeJS.ErrnoException).code !== 'ENOENT') throw e
    }
    if (saved) {
      const { previous, ...journal }: Journal & { previous?: Journal } = JSON.parse(saved)
      if (journal.head === head) return journal
      if (previous?.head === head) return previous
    }
    // An edit from outside Studio starts a new history, without rewriting the document.
    return { head, author: '', undo: [], redo: [] }
  }

  async open(name: string): Promise<Snapshot> {
    const dir = this.dir(name)
    await projectDirectory(dir)
    const raw = await regularText(join(dir, file))
    const revision = digest(raw)
    const project: Project = JSON.parse(raw)
    const journal = await this.journal(dir, revision)
    return { name, revision, project, diagnostics: inspect(project), author: journal.author,
      undo: !!journal.undo.length, redo: !!journal.redo.length }
  }

  async revision(name: string) {
    await projectDirectory(this.dir(name))
    return digest(await regularText(join(this.dir(name), file)))
  }

  private async exclusive<T>(name: string, revision: string, fn: (snapshot: Snapshot, dir: string) => Promise<T>) {
    const dir = this.dir(name)
    await projectDirectory(dir)
    const unlock = await lockfile.lock(dir, { lockfilePath: join(dir, '.lock'), retries: { retries: 5, minTimeout: 40 } })
    try {
      const snapshot = await this.open(name)
      if (revision !== snapshot.revision) throw new Conflict()
      return await fn(snapshot, dir)
    } finally { await unlock() }
  }

  private async save(before: Snapshot, project: Project, author: string, journal: Journal, dryRun = false) {
    const diagnostics = inspect(project)
    const body = serialize(project)
    const revision = digest(body)
    if (revision === before.revision) return before
    if (dryRun) return { ...before, project, diagnostics }
    const dir = this.dir(before.name)
    const local = await folder(dir, '.studio')
    const old = await regularText(join(dir, file))
    if (digest(old) !== before.revision) throw new Conflict()
    await atomicWrite(join(local, before.revision), old)
    journal.head = revision
    journal.author = author
    // Keep the last committed history readable until the project rename commits.
    const previous = await this.journal(dir, before.revision)
    await atomicWrite(join(local, 'history.json'), serialize({ ...journal, previous }))
    await atomicWrite(join(dir, file), body)
    return this.open(before.name)
  }

  private async advance(dir: string, head: string) {
    const journal = await this.journal(dir, head)
    journal.undo.push(head)
    journal.redo = []
    return journal
  }

  apply(name: string, revision: string, changes: Change[], author: string, dryRun = false) {
    return this.exclusive(name, revision, async (snapshot, dir) => {
      const next = applyChanges(snapshot.project, changeSchema.array().min(1).parse(changes))
      return this.save(snapshot, next, author, await this.advance(dir, revision), dryRun)
    })
  }

  history(name: string, revision: string, direction: 'undo' | 'redo', author: string) {
    return this.exclusive(name, revision, async (snapshot, dir) => {
      const journal = await this.journal(dir, revision)
      const target = journal[direction].pop()
      if (!target || !/^[a-f0-9]{64}$/.test(target)) throw Error('没有可用历史记录')
      journal[direction === 'undo' ? 'redo' : 'undo'].push(revision)
      const body = await regularText(join(dir, '.studio', target))
      if (digest(body) !== target) throw Error('历史记录损坏')
      return this.save(snapshot, JSON.parse(body), author, journal)
    })
  }

  addAsset(name: string, revision: string, path: string, bytes: Buffer, author: string) {
    assertPath(path)
    if (bytes.length > 64 * 1024 * 1024) throw Error('单个素材超过 64 MiB')
    return this.exclusive(name, revision, async (snapshot, dir) => {
      const project = structuredClone(snapshot.project)
      const output = join(dir, 'files', path)
      if ([...project.assets, ...Object.keys(project.sources)].some(p => p.toLowerCase() === path.toLowerCase())) throw Error('已存在同名文件')
      await folder(dir, 'files', ...path.split('/').slice(0, -1))
      // Removed assets can still be referenced by undo. Never replace them in place.
      try { await writeFile(output, bytes, { flag: 'wx' }) }
      catch (e) {
        if ((e as NodeJS.ErrnoException).code !== 'EEXIST') throw e
        const old = await lstat(output)
        if (!old.isFile() || old.size !== bytes.length || !(await readFile(output)).equals(bytes)) {
          throw Error('历史修订仍引用同名文件，请为新素材选择其他路径')
        }
      }
      project.assets.push(path)
      return this.save(snapshot, project, author, await this.advance(dir, revision))
    })
  }

  build(name: string, revision: string, buildNative = false) {
    return this.exclusive(name, revision, async (snapshot, dir) => {
      const errors = snapshot.diagnostics.filter(d => d.severity === 'error')
      if (errors.length) throw Error(errors.map(d => d.path + ' ' + d.message).join('\n'))
      const output = join(dir, 'dist', name + '.event')
      await folder(dir, 'dist')
      const info = await pack(materialize(snapshot.project), join(dir, 'files'), output, buildNative)
      return { output, ...info }
    })
  }
}
