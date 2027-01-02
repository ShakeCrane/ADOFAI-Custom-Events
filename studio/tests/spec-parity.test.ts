import assert from 'node:assert/strict'
import { readdir, readFile } from 'node:fs/promises'
import { resolve } from 'node:path'
import test from 'node:test'
import {
  CAPABILITIES,
  CONTROL_KEYS,
  CORE_VERSION,
  DECORATION_PASSTHROUGH_PARAMS,
  EXAMPLE_INDEX,
  NATIVE_ACTIONS,
  RESERVED_PARAMS,
  SANDBOX_LIMITS,
  SCRIPT_CALLBACKS,
  SCRIPT_SIGNATURES,
  renderCompleteSpecMarkdown,
  renderLlmsTxt,
} from '../shared/spec.js'

const repoRoot = resolve(import.meta.dirname, '..', '..')
const readRepo = (rel: string) => readFile(resolve(repoRoot, rel), 'utf8')

function extractQuotedStrings(block: string): string[] {
  return [...block.matchAll(/"([^"]+)"/g)].map(m => m[1])
}

test('spec capabilities match frozen CoreServices.SupportedCapabilities exactly', async () => {
  const src = await readRepo('src/PEV.Core/Core/CoreServices.cs')
  const versionMatch = src.match(/CoreVersion\s*=>\s*"([^"]+)"/)
  assert.equal(versionMatch?.[1], CORE_VERSION)

  const block = src.match(/SupportedCapabilities\s*=\s*new HashSet<string>\([^)]*\)\s*\{([\s\S]*?)\};/)
  assert.ok(block, 'SupportedCapabilities block not found in CoreServices.cs')
  const coreCaps = new Set(extractQuotedStrings(block[1]))
  const specCaps = new Set(CAPABILITIES.map(c => c.id))
  assert.deepEqual(specCaps, coreCaps)
})

test('spec control keys match frozen ArbitrationContracts.ControlKeys exactly', async () => {
  const src = await readRepo('src/PEV.Contracts/Arbitration/ArbitrationContracts.cs')
  const block = src.match(/public static class ControlKeys\s*\{([\s\S]*?)\}/)
  assert.ok(block, 'ControlKeys class not found')
  const coreKeys = new Set([...block[1].matchAll(/public const string (\w+)\s*=\s*"([^"]+)"/g)].map(m => `${m[1]}=${m[2]}`))
  const specKeys = new Set(CONTROL_KEYS.map(k => `${k.constant.replace(/^ControlKeys\./, '')}=${k.key}`))
  assert.deepEqual(specKeys, coreKeys)
})

test('spec native actions match frozen ChartCompilerHost whitelist exactly', async () => {
  const src = await readRepo('src/PEV.Host.ADOFAI/ChartCompilerHost.cs')
  const switchBlock = src.match(/switch\s*\(eventTypeName\)\s*\{([\s\S]*?)\}/)
  assert.ok(switchBlock, 'eventTypeName switch not found')
  const coreTypes = new Set([...switchBlock[1].matchAll(/case\s+"([^"]+)"/g)].map(m => m[1]))
  const specTypes = new Set(NATIVE_ACTIONS.map(a => a.type))
  assert.deepEqual(specTypes, coreTypes)

  const maxRows = Number(src.match(/MaxRowsPerChart\s*=\s*(\d+)/)?.[1])
  assert.equal(SANDBOX_LIMITS.maxChartCompileRows, maxRows)
})

test('spec sandbox limits, callbacks and pev.* API match frozen ScriptSandbox.cs', async () => {
  const src = await readRepo('src/PEV.Core/Runtime/ScriptSandbox.cs')
  const constNum = (name: string, seen: string[] = []): number => {
    assert.ok(!seen.includes(name), `Constant cycle: ${[...seen, name].join(' -> ')}`)
    const m = src.match(new RegExp(`const\\s+\\w+\\s+${name}\\s*=\\s*([^;]+);`))
    assert.ok(m, `Constant ${name} not found in ScriptSandbox.cs`)
    const expr = m[1].replaceAll('_', '').trim()
    // Follow simple same-file aliases (for example ScriptProcessBudget.EngineMemoryBytes).
    const alias = expr.match(/^(?:[A-Za-z_]\w*\.)?([A-Za-z_]\w*)$/)
    if (alias) return constNum(alias[1], [...seen, name])
    return expr.replace(/\b[A-Za-z_]\w*\b/g, token => String(constNum(token, [...seen, name])))
      .split('*').map(part => Number(part.trim())).reduce((a, b) => a * b, 1)
  }
  assert.equal(SANDBOX_LIMITS.maxMemoryBytes, constNum('MaxMemoryBytes'))
  assert.equal(SANDBOX_LIMITS.maxArraySize, constNum('MaxArraySize'))
  assert.equal(SANDBOX_LIMITS.maxStatementsPerCall, constNum('MaxStatementsPerCall'))
  assert.equal(SANDBOX_LIMITS.coldStartBudgetMs, constNum('ColdStartBudgetMs'))
  assert.equal(SANDBOX_LIMITS.lifecycleBudgetMs, constNum('LifecycleBudgetMs'))
  assert.equal(SANDBOX_LIMITS.warmupCallBudgetMs, constNum('WarmupCallBudgetMs'))
  assert.equal(SANDBOX_LIMITS.frameBudgetMs, constNum('FrameBudgetMs'))
  assert.equal(SANDBOX_LIMITS.maxJsonBytes, constNum('MaxJsonBytes'))
  assert.equal(SANDBOX_LIMITS.maxJsonDepth, constNum('MaxJsonDepth'))
  assert.equal(SANDBOX_LIMITS.maxOverlayBoxes, constNum('MaxOverlayBoxes'))
  assert.equal(SANDBOX_LIMITS.maxDecoQuads, constNum('MaxDecoQuads'))
  assert.equal(SANDBOX_LIMITS.maxCompileEmits, constNum('MaxCompileEmits'))
  assert.equal(SANDBOX_LIMITS.maxControlKeys, constNum('MaxControlKeys'))
  assert.equal(SANDBOX_LIMITS.maxKeyLength, constNum('MaxKeyLength'))
  assert.equal(SANDBOX_LIMITS.maxShaderKeys, constNum('MaxShaderKeys'))
  assert.equal(SANDBOX_LIMITS.maxLiveEngines, constNum('MaxLiveEngines'))

  const callbacksInCore = new Set([...src.matchAll(/InvokeJs\("([^"]+)"/g)].map(m => m[1]))
  const callbacksInSpec = new Set(SCRIPT_CALLBACKS.map(c => c.name))
  assert.deepEqual(callbacksInSpec, callbacksInCore)

  const bootstrap = src.match(/BootstrapJs\s*=\s*@"([\s\S]*?)";/)
  assert.ok(bootstrap, 'BootstrapJs not found')
  const js = bootstrap[1]
  for (const sig of SCRIPT_SIGNATURES) {
    const parts = sig.slice(0, sig.indexOf('(')).split('.')
    assert.equal(parts[0], 'pev')
    const fnName = parts[parts.length - 1]
    assert.match(js, new RegExp(`\\b${fnName}\\s*:\\s*function\\b`), `Missing ${sig} in BootstrapJs`)
  }
})

test('spec reserved params and decoration passthrough match frozen EventManifest and DecorationParams', async () => {
  const manifestSrc = await readRepo('src/PEV.Core/Model/EventManifest.cs')
  const reservedBlock = manifestSrc.match(/ReservedParams\s*=\s*new HashSet<string>\([^)]*\)\s*\{([\s\S]*?)\};/)
  assert.ok(reservedBlock, 'ReservedParams not found')
  assert.deepEqual(new Set(RESERVED_PARAMS), new Set(extractQuotedStrings(reservedBlock[1])))

  const decoSrc = await readRepo('src/PEV.Core/Registry/DecorationParams.cs')
  const passBlock = decoSrc.match(/NativePassthroughWhitelist\s*=\s*new HashSet<string>\([^)]*\)\s*\{([\s\S]*?)\};/)
  assert.ok(passBlock, 'NativePassthroughWhitelist not found')
  assert.deepEqual(new Set(DECORATION_PASSTHROUGH_PARAMS), new Set(extractQuotedStrings(passBlock[1])))
})

test('spec example index matches template-events/*.event and exported AI docs are up to date', async () => {
  const files = (await readdir(resolve(repoRoot, 'template-events'))).filter(f => f.endsWith('.event')).sort()
  assert.deepEqual(EXAMPLE_INDEX.map(e => e.file).sort(), files)

  const exportedSpec = await readRepo('docs/AI-EVENT-SPEC.md')
  assert.equal(exportedSpec, renderCompleteSpecMarkdown(), 'docs/AI-EVENT-SPEC.md is out of date; run npm run docs in studio/')

  const exportedLlms = await readRepo('llms.txt')
  assert.equal(exportedLlms, renderLlmsTxt(), 'llms.txt is out of date; run npm run docs in studio/')
})

test('published JS pev.* API baseline is additive-only', async () => {
  const baseline = JSON.parse(await readRepo('tools/abi/PEV.Script-3.0.0.json')) as {
    callbacks: { name: string; signature: string }[]
    signatures: string[]
  }
  for (const saved of baseline.callbacks) {
    const current = SCRIPT_CALLBACKS.find(callback => callback.name === saved.name)
    assert.ok(current, `published callback was removed: ${saved.name}`)
    assert.equal(current.signature, saved.signature, `published callback signature changed: ${saved.name}`)
  }
  for (const signature of baseline.signatures)
    assert.ok(SCRIPT_SIGNATURES.includes(signature), `published pev.* signature was removed/changed: ${signature}`)
})
