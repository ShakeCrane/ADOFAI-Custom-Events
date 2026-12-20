import { createInterface } from 'node:readline'
import { dirname, isAbsolute } from 'node:path'
import { lstat, readFile } from 'node:fs/promises'
import { catalog, compileGraph } from '../shared/graph.js'
import { eventsOf } from '../shared/model.js'
import { projectTemplate } from '../shared/commands.js'
import { Workspace } from './workspace.js'

// Private stdin/stdout channel owned by the mod. No listening port or chart access.
const workspace = new Workspace()
const author = 'Studio'
async function localFile(path: string, limit: number) {
  if (!isAbsolute(path)) throw Error('请选择本地绝对路径')
  for (let dir = dirname(path); dir !== dirname(dir); dir = dirname(dir)) {
    if (!(await lstat(dir)).isDirectory()) throw Error('不支持链接目录')
  }
  const info = await lstat(path)
  if (!info.isFile() || info.nlink !== 1 || info.size > limit * 1024 * 1024) throw Error('文件无效或超过 ' + limit + ' MiB')
  return readFile(path)
}
async function dispatch(request: Record<string, any>) {
  const { op, name, revision, path } = request
  switch (op) {
    case 'list': return { names: await workspace.list(), catalog, root: workspace.root }
    case 'create': return workspace.create(name, request.packageId, projectTemplate.parse(request.template))
    case 'import': return workspace.importPackage(name, await localFile(path, 128))
    case 'open': return workspace.open(name)
    case 'apply': return workspace.apply(name, revision, request.changes, author)
    case 'undo': case 'redo': return workspace.history(name, revision, op, author)
    case 'asset': return workspace.addAsset(name, revision, request.target, await localFile(path, 64), author)
    case 'build': return workspace.build(name, revision, request.native === true)
    case 'compile': {
      const { project, revision: current } = await workspace.open(name)
      const event = eventsOf(project).find(e => e.id === request.id)
      if (!event || revision !== current) throw Error('请重新载入工程')
      return { code: compileGraph(project.graphs[event.id], event) }
    }
    default: throw Error('未知操作')
  }
}
for await (const raw of createInterface({ input: process.stdin, crlfDelay: Infinity })) {
  const line = raw.replace(/^\uFEFF/, '')
  if (!line) continue
  try { process.stdout.write(JSON.stringify({ data: await dispatch(JSON.parse(line)) }) + '\n') }
  catch (error) { process.stdout.write(JSON.stringify({ error: error instanceof Error ? error.message : String(error) }) + '\n') }
}
