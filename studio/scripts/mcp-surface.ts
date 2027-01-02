// Freeze the public Studio-over-MCP surface (tools, prompts, resources).
// Existing entries may not be removed, renamed or have required arguments tightened.
// New tools/prompts/resources and new optional arguments are additive.
import { mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { dirname, join, resolve } from 'node:path'
import { fileURLToPath } from 'node:url'
import { Client } from '@modelcontextprotocol/sdk/client/index.js'
import { StdioClientTransport } from '@modelcontextprotocol/sdk/client/stdio.js'

const STUDIO = resolve(dirname(fileURLToPath(import.meta.url)), '..')
const REPO = resolve(STUDIO, '..')
const BASELINE = resolve(REPO, 'tools/abi/PEV.Mcp-3.0.0.json')

type Schema = Record<string, unknown>
type SurfaceEntry = { required: string[]; properties: Record<string, Schema>; kind?: string }
type Surface = {
  tools: Record<string, SurfaceEntry>
  prompts: Record<string, SurfaceEntry>
  resources: Record<string, { uri?: string; mimeType?: string }>
}

function canonical(value: unknown): unknown {
  if (Array.isArray(value)) return value.map(canonical)
  if (value && typeof value === 'object') {
    const result: Record<string, unknown> = {}
    for (const key of Object.keys(value as Record<string, unknown>).sort()) {
      if (key === 'description' || key === 'title' || key === '$schema') continue
      result[key] = canonical((value as Record<string, unknown>)[key])
    }
    return result
  }
  return value
}

function normalizeEntry(def: Record<string, unknown>): SurfaceEntry {
  const schema = (def.inputSchema ?? def.argsSchema ?? { type: 'object', properties: {} }) as Schema
  const props = (schema.properties ?? {}) as Record<string, Schema>
  const properties: Record<string, Schema> = {}
  for (const name of Object.keys(props).sort()) properties[name] = canonical(props[name]) as Schema
  let required = Array.isArray(schema.required) ? [...(schema.required as string[])].sort() : []
  if (Array.isArray(def.arguments)) {
    // MCP prompts expose arguments as a list instead of a JSON schema.
    const requiredFromPrompt: string[] = []
    for (const raw of def.arguments as Array<Record<string, unknown>>) {
      const name = String(raw.name)
      properties[name] = canonical({ type: raw.required === true ? 'required' : 'optional' }) as Schema
      if (raw.required === true) requiredFromPrompt.push(name)
    }
    required = requiredFromPrompt.sort()
  }
  const entry: SurfaceEntry = { required, properties }
  if (typeof def.mimeType === 'string') entry.kind = def.mimeType
  return entry
}

async function collect(): Promise<Surface> {
  const home = mkdtempSync(join(tmpdir(), 'pev-mcp-surface-'))
  const client = new Client({ name: 'pev-mcp-surface', version: '1' })
  const errors: Error[] = []
  client.onerror = error => errors.push(error)
  try {
    await client.connect(new StdioClientTransport({
      command: process.execPath,
      args: ['--import', 'tsx', 'server/mcp.ts'],
      cwd: STUDIO,
      env: { ...process.env, PEV_STUDIO_HOME: home, PEV_STUDIO_ALLOW_UNSAFE_SIMULATION: '' } as Record<string, string>,
      stderr: 'pipe',
    }))
    const tools = (await client.listTools()).tools
    const prompts = (await client.listPrompts()).prompts
    const resources = (await client.listResources()).resources
    const surface: Surface = { tools: {}, prompts: {}, resources: {} }
    for (const tool of tools.sort((a, b) => a.name.localeCompare(b.name)))
      surface.tools[tool.name] = normalizeEntry(tool as unknown as Record<string, unknown>)
    for (const prompt of prompts.sort((a, b) => a.name.localeCompare(b.name)))
      surface.prompts[prompt.name] = normalizeEntry(prompt as unknown as Record<string, unknown>)
    for (const resource of resources.sort((a, b) => a.name.localeCompare(b.name)))
      surface.resources[resource.name] = { uri: resource.uri, mimeType: resource.mimeType }
    if (errors.length) throw new Error('MCP client errors: ' + errors.map(e => e.message).join('; '))
    return surface
  } finally {
    await client.close().catch(() => {})
    rmSync(home, { recursive: true, force: true })
  }
}

function compareGroup(prefix: string, oldGroup: Record<string, SurfaceEntry>, newGroup: Record<string, SurfaceEntry>, errors: string[], additions: string[]) {
  for (const [name, oldEntry] of Object.entries(oldGroup)) {
    const next = newGroup[name]
    if (!next) { errors.push(`${prefix}/${name}: removed`); continue }
    const oldRequired = new Set(oldEntry.required)
    for (const req of next.required) if (!oldRequired.has(req)) errors.push(`${prefix}/${name}: new required argument ${req}`)
    for (const [prop, schema] of Object.entries(oldEntry.properties)) {
      if (!(prop in next.properties)) errors.push(`${prefix}/${name}/${prop}: removed`)
      else if (JSON.stringify(schema) !== JSON.stringify(next.properties[prop]))
        errors.push(`${prefix}/${name}/${prop}: schema changed`)
    }
    for (const prop of Object.keys(next.properties)) {
      if (!(prop in oldEntry.properties)) additions.push(`${prefix}/${name}/${prop}: new optional argument`)
    }
  }
  for (const name of Object.keys(newGroup)) if (!(name in oldGroup)) additions.push(`${prefix}/${name}: new`)
}

function compare(oldSurface: Surface, newSurface: Surface): { errors: string[]; additions: string[] } {
  const errors: string[] = [], additions: string[] = []
  compareGroup('tools', oldSurface.tools, newSurface.tools, errors, additions)
  compareGroup('prompts', oldSurface.prompts, newSurface.prompts, errors, additions)
  for (const [name, oldEntry] of Object.entries(oldSurface.resources)) {
    const next = newSurface.resources[name]
    if (!next) { errors.push(`resources/${name}: removed`); continue }
    if (oldEntry.uri !== next.uri) errors.push(`resources/${name}: uri changed`)
    if (oldEntry.mimeType !== next.mimeType) errors.push(`resources/${name}: mimeType changed`)
  }
  for (const name of Object.keys(newSurface.resources)) if (!(name in oldSurface.resources)) additions.push(`resources/${name}: new`)
  return { errors, additions }
}

const surface = await collect()
if (process.argv.includes('--write-baseline')) {
  mkdirSync(dirname(BASELINE), { recursive: true })
  const payload = {
    contract: 1,
    productVersion: '3.0.0',
    note: 'Studio-over-MCP public surface frozen for PEV 3.0.0. Only additive tools/prompts/resources and optional arguments are allowed.',
    surface,
  }
  writeFileSync(BASELINE, JSON.stringify(payload, null, 2) + '\n', 'utf-8')
  console.log(`WROTE ${BASELINE} (${Object.keys(surface.tools).length} tools, ${Object.keys(surface.prompts).length} prompts, ${Object.keys(surface.resources).length} resources)`)
} else {
  const baseline = JSON.parse(readFileSync(BASELINE, 'utf-8')) as { surface: Surface }
  const { errors, additions } = compare(baseline.surface, surface)
  if (errors.length) {
    for (const error of errors) console.error('MCP ABI REGRESSION: ' + error)
    process.exit(1)
  }
  console.log(`PEV MCP public surface OK (${Object.keys(surface.tools).length} tools, ${Object.keys(surface.prompts).length} prompts, ${Object.keys(surface.resources).length} resources, additive=${additions.length})`)
}
