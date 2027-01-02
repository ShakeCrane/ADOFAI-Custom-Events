import assert from 'node:assert/strict'
import { mkdtemp, readFile, readdir, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { dirname, join } from 'node:path'
import { test, type TestContext } from 'node:test'
import { unpack } from '../server/packages.js'
import type { Diagnostic, Project } from '../shared/model.js'
import { validate } from '../shared/validate.js'
import { withHostEnumFixture, writeHostEnumFixture } from './host-enums-fixture.js'

function project(fields: Record<string, unknown> = {}): Project {
  return {
    format: 1, sources: { 'script/main.js': '' }, assets: [], graphs: {},
    manifest: { schema: 2, id: 'demo.test', version: '1', runtime: { script: 'script/main.js' }, ...fields },
  }
}

function errors(p: Project, options?: { hostEnumsPath?: string }) {
  return validate(p, options).filter(d => d.severity === 'error').map(d => d.path).sort()
}

function at(ds: Diagnostic[], path: string, severity: Diagnostic['severity'] = 'error') {
  const found = ds.find(d => d.path === path && d.severity === severity)
  assert.ok(found, `Missing ${severity} at ${path}: ${JSON.stringify(ds)}`)
  assert.ok(found.code)
  assert.match(found.message, /\p{Script=Han}/u)
}

async function enumOptions(t: TestContext) {
  const root = await mkdtemp(join(tmpdir(), 'pev-enum-fixture-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  return { hostEnumsPath: await writeHostEnumFixture(root) }
}

test('all seven shipped archives validate without changing imported data', async t => {
  const root = await mkdtemp(join(tmpdir(), 'pev-validate-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  const dir = join(import.meta.dirname, '../../template-events')
  const names = (await readdir(dir)).filter(name => name.endsWith('.event'))
  assert.equal(names.length, 7)
  // unpack() shells out to Python pack.py, which reads PEV_HOST_ENUMS_PATH from its env.
  await withHostEnumFixture(async hostEnumsPath => {
    for (const name of names) {
      const p = await unpack(await readFile(join(dir, name)), join(root, name))
      const before = structuredClone(p)
      assert.deepEqual(validate(p, { hostEnumsPath }), [], name)
      assert.deepEqual(p, before)
    }
  })
})

test('schema, fallback package ID and normalized paths for single-event imports without params', () => {
  assert.deepEqual(validate(project()), [])
  assert.deepEqual(validate(project({ events: [], kind: 'Action' })), [])
  assert.deepEqual(errors(project({ schema: '2', version: ' ', id: 'bad id', kind: 'other',
    preferredSlot: 2147483648, allowFirstFloor: 0, icon: 'missing.png' })), [
    '/events/0/allowFirstFloor', '/events/0/icon', '/events/0/id', '/events/0/kind',
    '/events/0/preferredSlot', '/packageId', '/schema', '/version',
  ])
  for (const packageId of ['.', 'x..y', 'a*b', 'a|b', 'a\x7fb', null]) {
    assert.deepEqual(errors(project({ packageId })), ['/packageId'])
  }
  for (const id of ['pev.missing', 'a/b', 'a:b', 'a\\b', 'a b', 42]) {
    assert.deepEqual(errors(project({ packageId: 'valid', id })), ['/events/0/id'])
  }
})

test('malformed collections report their own paths and keep checking other entries', () => {
  assert.deepEqual(errors(project({ events: {} })), ['/events'])
  const p = project({ events: [null, { id: 'one', params: {} }, { id: 'two', params: [1, null, {}] }] })
  assert.deepEqual(errors(p), ['/events/0', '/events/1/params', '/events/2/params/0', '/events/2/params/1',
    '/events/2/params/2/name', '/events/2/params/2/type'])
  assert.deepEqual(errors(project({ runtime: { tier: 'unknown' } })), ['/runtime/tier'])
  assert.deepEqual(errors(project({ icon: 0, script: false, decoration: { defaultColor: false } })),
    ['/events/0/decoration/defaultColor', '/events/0/icon', '/events/0/script'])
})

test('event IDs are case-sensitive but decoration markers are not; inherited icons are checked once', () => {
  const p = project({ icon: 'ICON.PNG', events: [
    { id: 'demo', kind: 'decoration' }, { id: 'Demo', kind: 'action' },
    { id: 'DEMO', kind: 'Decoration', decoration: { defaultTag: 'internal' } }, { id: 'Demo' },
  ] })
  assert.deepEqual(errors(p), ['/events/2/decoration/defaultTag', '/events/2/id', '/events/3/id', '/icon'])
  p.assets.push('icon.png')
  p.manifest.events.length = 2
  assert.deepEqual(validate(p), [])
})

test('a graph supplies its own script, not the script required by a different event', () => {
  const p = project({ events: [{ id: 'a', script: 'stale.js' }] })
  p.sources = {}
  p.graphs.a = { nodes: [] }
  assert.deepEqual(validate(p), [])
  delete p.manifest.runtime.script
  assert.deepEqual(validate(p), [])
  p.manifest.events.push({ id: 'b' })
  assert.deepEqual(errors(p), ['/runtime/script'])
  p.manifest.events[1].script = 'other.js'
  assert.deepEqual(errors(p), ['/events/1/script'])
  p.sources['other.js'] = ''
  assert.deepEqual(validate(p), [])
  p.graphs = {}
  assert.deepEqual(errors(p), ['/events/0/script', '/runtime/script'])
})

for (const tier of ['native', 'hybrid']) {
  test(`${tier}: C# sources downgrade only a missing assembly, never invalid declarations`, () => {
    const runtime = { tier, assembly: 'runtime/Example.dll', entryType: 'Example.Module', script: 'script/main.js' }
    const p = project({ runtime })
    p.sources = {}
    if (tier === 'hybrid') {
      at(validate(p), '/runtime/script')
      p.sources['script/main.js'] = ''
    }
    assert.deepEqual(errors(p), ['/runtime/assembly'])
    p.sources[tier === 'native' ? 'src/Example.cs' : 'src/Example.CS'] = 'class Example {}'
    const ds = validate(p)
    assert.equal(ds.length, 1)
    at(ds, '/runtime/assembly', 'warning')
    if (tier === 'hybrid') {
      delete p.sources['script/main.js']
      assert.deepEqual(errors(p), ['/runtime/script'])
      p.sources['script/main.js'] = ''
    }
    p.assets.push('Runtime/Example.DLL')
    assert.deepEqual(validate(p), [])
    p.assets.push('runtime/other/EXAMPLE.dll')
    assert.deepEqual(errors(p), ['/assets/1'])
    p.assets = []
    runtime.entryType = ' '
    for (const path of ['', '../bad.dll', 'bad.dll', 'runtime/Example.exe', 'runtime/CONIN$.dll']) {
      runtime.assembly = path
      assert.deepEqual(errors(p), ['/runtime/assembly', '/runtime/entryType'])
    }
  })
}

test('carrier names, type overrides and duplicate parameters are scoped to each event', () => {
  const names = ['eventType', 'Floor', 'ACTIVE', 'visible', 'locked', 'selectTarget', '__PeVprivate', 'x\x7fy']
  const params = [...names, 'maskingTarget', 'decorationImage', 'angleOffset', 'tag', 'Tag']
    .map(name => ({ name, type: 'Int' }))
  params.push({ name: ' tag ', type: 'String' })
  const ds = validate(project({ events: [{ id: 'a', params }, { id: 'b', kind: 'decoration', params }] }))
  const expected: string[] = []
  for (const i of [0, 1]) {
    const path = `/events/${i}/params/`
    names.forEach((_, j) => expected.push(path + j + '/name'))
    expected.push(path + '11/type', path + '13/name')
  }
  expected.push('/events/0/params/10/type', '/events/1/params/8/name', '/events/1/params/9/name')
  assert.deepEqual(ds.map(d => d.path).sort(), expected.sort())
})

test('Choice keys use ordinal equality, identifier rules, a matching default and at most 64 entries', () => {
  const choice = (options: unknown, value?: unknown) => project({ params: [{ name: 'mode', type: 'Choice', options, default: value }] })
  const path = '/events/0/params/0/'
  assert.deepEqual(validate(choice(['Foo', 'foo', { value: ' _1 ', label: 'One' }], '_1')), [])
  const ds = validate(choice(['On', { value: 'On' }, 'value__', '9x', 'bad-key', null, 'A'.repeat(65)], 'on'))
  for (const name of ['options/1/value', 'options/2', 'options/3', 'options/4', 'options/5', 'options/6', 'default']) {
    at(ds, path + name)
  }
  for (const list of [null, [], 'One', Array.from({ length: 65 }, (_, i) => 'A' + i)]) {
    at(validate(choice(list)), path + 'options')
  }
  at(validate(choice(['One'])), path + 'default')
})

test('conditions resolve forward references, scalar pairs, choices and native decoration properties', () => {
  const p = project({ kind: 'decoration', params: [
    { name: 'amount', type: 'Float', showIf: ['mode', 'On', 'enabled', 'true'], hideIf: ['opacity', 0] },
    { name: 'mode', type: 'Choice', options: ['On', 'Off'], default: 'On' },
    { name: 'enabled', type: 'Bool', default: true },
  ] })
  assert.deepEqual(validate(p), [])
  const [first, second, third] = p.manifest.params
  first.showIf = ['mode', 'Other', 'enabled', 4, 'missing', 'yes']
  first.hideIf = ['mode']
  second.showIf = 'enabled'
  third.hideIf = ['amount', {}]
  assert.deepEqual(errors(p), ['0/hideIf', '0/showIf/1', '0/showIf/3', '0/showIf/4', '1/showIf', '2/hideIf/1']
    .map(path => '/events/0/params/' + path))
})

test('parameter defaults are type checked and numeric bounds are inclusive', async t => {
  const { hostEnumsPath } = await enumOptions(t)
  const params = [
    { name: 'power', type: 'Float', default: 1, min: -1, max: 1 },
    { name: 'count', type: 'Int', default: 0, min: 0 },
    { name: 'tile', type: 'Tile', default: [-1, 'End'] },
    { name: 'point', type: 'Vector2', default: [0, -1] },
    { name: 'pair', type: 'FloatPair', default: [1, 2] },
    { name: 'flag', type: 'Bool', default: false },
    { name: 'tint', type: 'Color', default: 'FFaa45ff' },
    { name: 'note', type: 'LongString', default: '' },
    { name: 'ease', type: 'Enum:Ease', default: 'OutQuad' },
  ]
  assert.deepEqual(validate(project({ params }), { hostEnumsPath }), [])
  const bad = [2, 1.1, [1, 'Nowhere'], [0, Infinity], [1], 1, 'orange', false, {}]
  assert.deepEqual(errors(project({ params: params.map((p, i) => ({ ...p, default: bad[i] })) }), { hostEnumsPath }),
    params.map((_, i) => `/events/0/params/${i}/default`))
  const ds = validate(project({ params: [
    { name: 'x', type: 'Float', min: 4, max: 2 },
    { name: 'y', type: 'Int', min: '2', max: NaN, default: 2147483648 },
    { name: 'z', type: 'Float', default: Infinity },
    { name: 'badBound', type: 'Float', default: 2, min: { toString: null }, max: 1 },
  ] }), { hostEnumsPath })
  for (const path of ['0/min', '1/min', '1/max', '1/default', '2/default', '3/min', '3/default']) {
    at(ds, '/events/0/params/' + path)
  }
})

test('strict host-contract parity: enum, rating, bounds, tile direction and missing FloatPair default', async t => {
  const { hostEnumsPath } = await enumOptions(t)
  const invalid = [
    { name: 'choiceBound', type: 'Choice', options: ['A'], default: 'A', min: 0 },
    { name: 'boolBound', type: 'Bool', default: false, max: 1 },
    { name: 'stringBound', type: 'String', default: '', min: 1 },
    { name: 'ratingHuge', type: 'Rating', default: 1e20 },
    { name: 'ratingOverflow', type: 'Rating', default: 2147483648 },
    { name: 'ratingDecimalBound', type: 'Rating', default: 1, min: 0.5 },
    { name: 'tileDecimalBound', type: 'Tile', default: [0, 'ThisTile'], min: 0.5 },
    { name: 'tileLower', type: 'Tile', default: [0, 'thistile'] },
    { name: 'easeMember', type: 'Enum:Ease', default: 'DefinitelyNotEase' },
    { name: 'easeNumericString', type: 'Enum:Ease', default: '6' },
    { name: 'enumMissing', type: 'Enum:NoSuchEnum', default: 'A' },
    { name: 'enumAssembly', type: 'Enum:NoSuch.Type, NoSuchAssembly', default: 'A' },
    { name: 'ambiguousType', type: 'Enum:Type', default: 'All' },
    { name: 'ambiguousPropertyType', type: 'Enum:PropertyType', default: 'Bool' },
    { name: 'ambiguousFullName', type: 'Enum:System.ExceptionResource', default: 'Argument_CannotExtractScalar' },
    { name: 'floatPairMissing', type: 'FloatPair' },
    { name: 'badUnit', type: 'Float', default: 0, unit: { x: 1 } },
    { name: 'badGroup', type: 'Float', default: 0, group: ['g'] },
    { name: 'badFileKind', type: 'File', default: '', fileKind: { k: 1 } },
  ]
  for (const param of invalid) {
    assert.ok(errors(project({ params: [param] }), { hostEnumsPath }).length > 0, 'invalid parameter passed validate: ' + JSON.stringify(param))
  }
  const valid = [
    { name: 'rating', type: 'Rating', default: 2.5, min: 0, max: 5 },
    { name: 'tile', type: 'Tile', default: [-1, 'End'], min: -4, max: 4 },
    { name: 'ease', type: 'Enum:Ease', default: 'OutQuad' },
    { name: 'easeNumber', type: 'Enum:Ease', default: 6 },
    { name: 'easeZero', type: 'Enum:Ease' },
    { name: 'placement', type: 'Enum:DecPlacementType', default: 0 },
    { name: 'levelType', type: 'Enum:LevelEventType', default: 'SetSpeed' },
    { name: 'day', type: 'Enum:System.DayOfWeek', default: 1 },
    { name: 'day2', type: 'Enum:DayOfWeek', default: 'Monday' },
    { name: 'http', type: 'Enum:System.Net.HttpStatusCode', default: 'Processing' },
    { name: 'exceptionResource', type: 'Enum:System.ExceptionResource, mscorlib', default: 'Arg_ArrayPlusOffTooSmall' },
    { name: 'pair', type: 'FloatPair', default: [1, 2], min: -4, max: 4 },
  ]
  assert.deepEqual(validate(project({ params: valid }), { hostEnumsPath }), [])
})

test('Enum validation fails closed without an explicit local catalog while non-Enum checks continue', () => {
  const previous = process.env.PEV_HOST_ENUMS_PATH
  delete process.env.PEV_HOST_ENUMS_PATH
  try {
    assert.deepEqual(validate(project({ params: [
      { name: 'count', type: 'Int', default: 1, min: 0, max: 3 },
      { name: 'mode', type: 'Choice', options: ['A', 'B'], default: 'A' },
      { name: 'flag', type: 'Bool', default: true },
    ] })), [])
    const ds = validate(project({ params: [
      { name: 'ease', type: 'Enum:Ease', default: 'OutQuad' },
      { name: 'broken', type: 'Int', default: 'not-an-int' },
      { name: 'easeNumeric', type: 'Enum:Ease', default: 6 },
    ] }))
    const unavailable = ds.filter(d => d.code === 'param.enumUnavailable')
    assert.equal(unavailable.length, 2)
    for (const diagnostic of unavailable) {
      assert.equal(diagnostic.severity, 'error')
      assert.match(diagnostic.path, /^\/events\/0\/params\/(0|2)\/type$/)
      assert.match(diagnostic.message, /PEV_HOST_ENUMS_PATH/)
      assert.match(diagnostic.message, /\p{Script=Han}/u)
    }
    // Without a catalog, no member/default verdict is invented for Enum parameters.
    assert.ok(!ds.some(d => d.path === '/events/0/params/0/default' || d.path === '/events/0/params/2/default'))
    at(ds, '/events/0/params/1/default')
  } finally {
    if (previous === undefined) delete process.env.PEV_HOST_ENUMS_PATH
    else process.env.PEV_HOST_ENUMS_PATH = previous
  }
})

test('a missing, unreadable or malformed explicit catalog only blocks Enum parameters', async t => {
  const root = await mkdtemp(join(tmpdir(), 'pev-enum-bad-'))
  t.after(() => rm(root, { recursive: true, force: true }))
  const nonEnum = project({ params: [{ name: 'count', type: 'Int', default: 1 }] })
  const enumProject = project({ params: [{ name: 'ease', type: 'Enum:Ease', default: 'OutQuad' }] })
  const missing = join(root, 'missing.json')
  assert.deepEqual(validate(nonEnum, { hostEnumsPath: missing }), [])
  for (const [path, content] of [
    [missing, undefined],
    [join(root, 'broken.json'), '{'],
    [join(root, 'wrong-format.json'), JSON.stringify({ format: 'not-a-catalog', enums: {} })],
    [join(root, 'wrong-count.json'), JSON.stringify({ format: 'pev-host-enums-v1', enums: {}, source: { enumCount: 1, assembliesScanned: 1 } })],
  ] as const) {
    if (content !== undefined) await writeFile(path, content, 'utf8')
    const ds = validate(enumProject, { hostEnumsPath: path })
    const diagnostic = ds.find(d => d.code === 'param.enumUnavailable')
    assert.ok(diagnostic, `expected enum-unavailable diagnostic for ${path}: ${JSON.stringify(ds)}`)
    assert.equal(diagnostic.path, '/events/0/params/0/type')
    assert.equal(diagnostic.severity, 'error')
  }
})

test('PEV_HOST_ENUMS_PATH enables Enum validation explicitly and is never auto-discovered', async t => {
  const { hostEnumsPath } = await enumOptions(t)
  const previous = process.env.PEV_HOST_ENUMS_PATH
  try {
    process.env.PEV_HOST_ENUMS_PATH = hostEnumsPath
    assert.deepEqual(validate(project({ params: [{ name: 'ease', type: 'Enum:Ease', default: 'OutQuad' }] })), [])
    const bad = validate(project({ params: [{ name: 'ease', type: 'Enum:Ease', default: 'DefinitelyNotEase' }] }))
    at(bad, '/events/0/params/0/default')
    assert.ok(!bad.some(d => d.code === 'param.enumUnavailable'))
    // An explicit option wins over the environment; a missing env path fails closed only for Enum.
    process.env.PEV_HOST_ENUMS_PATH = join(dirname(hostEnumsPath), 'missing.json')
    assert.deepEqual(validate(project({ params: [{ name: 'ease', type: 'Enum:Ease', default: 'OutQuad' }] }),
      { hostEnumsPath }), [])
    const missing = validate(project({ params: [{ name: 'ease', type: 'Enum:Ease', default: 'OutQuad' }] }))
    assert.ok(missing.some(d => d.code === 'param.enumUnavailable'))
  } finally {
    if (previous === undefined) delete process.env.PEV_HOST_ENUMS_PATH
    else process.env.PEV_HOST_ENUMS_PATH = previous
  }
})

test('visibility comparison values match host Int/Float/Bool conversion rules', () => {
  const condition = (target: string, value: unknown) => project({ params: [
    { name: 'n', type: 'Int', default: 0 },
    { name: 'r', type: 'Rating', default: 0 },
    { name: 'f', type: 'Float', default: 0 },
    { name: 'b', type: 'Bool', default: false },
    { name: 'guard', type: 'Int', default: 0, showIf: [target, value] },
  ] })
  for (const [target, value] of [['n', '1.5'], ['r', '2147483648'], ['f', 'abc'], ['f', 'NaN'], ['b', 'yes']] as const) {
    assert.ok(errors(condition(target, value)).length > 0, `invalid condition passed: ${target}=${value}`)
  }
  for (const [target, value] of [['n', '1'], ['r', 2], ['f', '0.5'], ['b', true], ['b', 'Enabled']] as const) {
    assert.deepEqual(validate(condition(target, value)), [], `valid condition rejected: ${target}=${value}`)
  }
  const native = (field: string, value: unknown) => project({ kind: 'decoration', params: [
    { name: 'guard', type: 'Int', default: 0, showIf: [field, value] },
  ] })
  for (const [field, value] of [['rotation', 'abc'], ['depth', 'abc'], ['depth', '1.5'], ['opacity', 'NaN']] as const) {
    assert.ok(errors(native(field, value)).length > 0, `invalid native condition passed: ${field}=${value}`)
  }
  for (const [field, value] of [['rotation', '45.5'], ['depth', '5'], ['opacity', 0]] as const) {
    assert.deepEqual(validate(native(field, value)), [], `valid native condition rejected: ${field}=${value}`)
  }
  const styled = (nativeType: string, field: string, value: unknown) => project({ kind: 'decoration', params: [
    { name: 'guard', type: 'Int', default: 0, showIf: [field, value] },
  ], decoration: { nativeType } })
  for (const [nativeType, field, value] of [
    ['AddParticle', 'opacity', '50'], ['AddParticle', 'tile', 'Start'], ['AddText', 'hitbox', 'None'],
    ['AddText', 'tile', 'Start'], ['AddObject', 'color', 'abc'], ['AddObject', 'opacity', '50'],
  ] as const) {
    assert.ok(errors(styled(nativeType, field, value)).length > 0, `native field absent from family passed: ${nativeType}/${field}`)
  }
  for (const [nativeType, field, value] of [
    ['AddParticle', 'depth', '5'], ['AddText', 'opacity', '50'], ['AddObject', 'rotation', '45.5'],
  ] as const) {
    assert.deepEqual(validate(styled(nativeType, field, value)), [], `valid family native condition rejected: ${nativeType}/${field}`)
  }
})

test('locale maps support partial translations and plain strings; file defaults are chart-relative', () => {
  const p = project({
    name: 'Demo', groups: [{ name: 'main', default: true, label: { ja: '主' } }],
    settings: [{ name: 'preview', default: false, label: 'Preview' }],
    params: [
      { name: 'image', type: 'File', fileType: 'Image', default: 'tiles/image.png' },
      { name: 'lut', type: 'String', fileKind: 'Asset', default: 'custom.cube' },
      { name: 'description', type: 'String', default: '../not-a-path' },
      { name: 'info', type: 'Note', note: { 'zh-TW': '說明' } },
    ],
  })
  assert.deepEqual(validate(p), [])
  p.manifest.params[0].default = 'C:\\private.png'
  p.manifest.params[1].default = '../custom.cube'
  p.manifest.params[2].fileKind = 42
  p.manifest.params[3].note = { 'en/us~x': 3 }
  p.manifest.settings[0].label = []
  p.manifest.groups[0].label.ja = ' '
  assert.deepEqual(errors(p), ['/events/0/groups/0/label/ja', '/events/0/params/0/default', '/events/0/params/1/default',
    '/events/0/params/2/fileKind', '/events/0/params/3/note/en~1us~0x', '/settings/0/label'])
})

test('runtime-only export capability and unknown native decoration types are rejected', () => {
  const p = project({
    capabilities: { required: ['storage.v2'], optional: ['scope.export-only'] },
    events: [{ id: 'demo.obj', kind: 'decoration', name: { en: 'Object' }, decoration: { nativeType: 'AddSprite' } }],
  })
  const ds = validate(p)
  assert.ok(ds.some(d => d.path === '/capabilities/optional/0' && d.severity === 'error'))
  assert.ok(ds.some(d => d.path === '/events/0/decoration/nativeType' && d.severity === 'error'))
})

test('required capabilities must be supported by the tier; optional names can target future versions', () => {
  const p = project({ capabilities: { required: ['STORAGE.v2', 'runtime.stable-floor-order'], optional: ['future'] } })
  assert.deepEqual(validate(p), [])
  p.manifest.capabilities = {
    required: ['storage.v2', 'camera.pass-stages', 'unknown'], optional: ['Storage.v2', ' x', 'a'.repeat(129), false], 'a/b': [],
  }
  assert.deepEqual(errors(p), ['a~1b', 'optional/0', 'optional/1', 'optional/2', 'optional/3', 'required/1', 'required/2']
    .map(path => '/capabilities/' + path))
  p.manifest.capabilities = { required: 'storage.v2' }
  assert.deepEqual(errors(p), ['/capabilities/required'])
  p.manifest.capabilities = { optional: Array.from({ length: 129 }, (_, i) => 'feature' + i) }
  assert.deepEqual(errors(p), ['/capabilities'])
})

test('package inventory checks safe paths, file conflicts, case folding and JSON pointers', () => {
  const p = project({ runtime: { script: 'SCRIPT\\Main.js' } })
  assert.deepEqual(validate(p), [])
  const unsafe = ['../x', 'C:/x', 'aux.txt', 'COM¹.dll', 'dir /x', 'dir//x', 'x/'.repeat(64) + 'y', '😀'.repeat(128)]
  p.sources['a/~b/../c'] = ''
  p.assets = [...unsafe, 'Script/MAIN.js', 'Manifest.JSON', 'script']
  const ds = validate(p)
  at(ds, '/sources/a~1~0b~1..~1c')
  p.assets.forEach((_, i) => at(ds, '/assets/' + i))
  for (const script of unsafe) {
    const [d] = validate(project({ runtime: { script } }))
    assert.equal(d.path, '/runtime/script')
    assert.equal(d.code, 'file.path')
  }
})

test('script limits count UTF-8 bytes and runtime DLLs have a package-wide limit', () => {
  const p = project()
  p.sources['script/main.js'] = '界'.repeat(Math.ceil(4 * 1024 * 1024 / 3))
  assert.deepEqual(errors(p), ['/runtime/script'])
  p.manifest.runtime = { tier: 'native', assembly: 'runtime/0.dll', entryType: 'Demo.Module' }
  p.assets = Array.from({ length: 65 }, (_, i) => 'runtime/' + i + '.dll')
  assert.deepEqual(errors(p), ['/runtime/assembly'])
  p.assets.pop()
  assert.deepEqual(validate(p), [])
})
