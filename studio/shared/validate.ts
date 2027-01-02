import { eventsOf, type Diagnostic, type Project } from './model.js'
import { readFileSync, statSync } from 'node:fs'

type Fields = Record<string, unknown>
type Report = (code: string, path: string, message: string, severity?: Diagnostic['severity']) => void

const object = (v: unknown): v is Fields => typeof v === 'object' && v !== null && !Array.isArray(v)
const text = (v: unknown) => typeof v === 'string' ? v.trim() : ''
const supplied = (v: unknown) => v != null && v !== ''
const int32 = (v: unknown): v is number => typeof v === 'number' && Number.isInteger(v) && v >= -2147483648 && v <= 2147483647
const finite = (v: unknown): v is number => typeof v === 'number' && Number.isFinite(Math.fround(v))
const pointer = (key: string) => key.replaceAll('~', '~0').replaceAll('/', '~1')
const control = /[\x00-\x1f\x7f-\x9f]/

// pack_event.py uses single-code-point uppercase, without expansions such as ß → SS.
function folded(value: string) {
  return Array.from(value, c => {
    const upper = c.toUpperCase()
    return upper.length === c.length ? upper : c
  }).join('')
}

function objects(value: unknown, path: string, report: Report, visit: (item: Fields, at: string) => void) {
  if (value === undefined) return
  if (!Array.isArray(value)) return report('array', path, '请填写数组，或移除此字段。')
  value.forEach((item, i) => {
    if (object(item)) visit(item, `${path}/${i}`)
    else report('object', `${path}/${i}`, '此处需要一个对象。')
  })
}

function safePath(path: string) {
  if (!path.trim() || path.length > 1024 || /[\p{Cc}\p{Cs}:*?"<>|]/u.test(path)) return false
  const parts = path.split(/[\\/]/)
  return parts.length <= 64 && parts.every(part => part.length > 0 && part.length <= 255 &&
    !/[. ]$/.test(part) && !/^(?:CON|CONIN\$|CONOUT\$|AUX|PRN|NUL|(?:COM|LPT)[0-9¹²³]) *(?:\.|$)/i.test(part))
}

const MiB = 1024 * 1024
const utf8 = new TextEncoder()
const dll = /^runtime\/.+\.dll$/i

// Asset bytes aren't available in the editor. Count only sizes we can prove here.
function packageFiles(project: Project, native: boolean, report: Report) {
  const sizes = new Map<string, number>()
  const folders = new Set<string>()
  const dllNames = new Set<string>()
  let bytes = 0, directoryBytes = 0
  function add(name: string, path: string, size: number) {
    // Unlike manifest references, Studio's inventory uses canonical '/' separators.
    if (typeof name !== 'string' || name.includes('\\') || !safePath(name)) {
      report('file.path', path, '请用安全的包内相对路径，去掉空目录、..、设备名和非法字符。')
      return
    }
    const key = folded(name)
    if (sizes.has(key)) return report('file.duplicate', path, `包内已有同名文件「${name}」，请改名（不区分大小写）。`)
    let conflict = folders.has(key)
    for (let i = key.indexOf('/'); i >= 0; i = key.indexOf('/', i + 1)) {
      const parent = key.slice(0, i)
      folders.add(parent)
      if (sizes.has(parent)) conflict = true
    }
    if (conflict) report('file.conflict', path, `「${name}」与包内目录或文件重名，请改名。`)
    sizes.set(key, size)
    bytes += size
    directoryBytes += 46 + utf8.encode(name).length
    if (size > 64 * MiB) report('file.size', path, '单个文件不能超过 64 MiB。')
    if (native && dll.test(name)) {
      const base = key.slice(key.lastIndexOf('/') + 1)
      if (dllNames.has(base)) report('runtime.dllDuplicate', path, `runtime/ 下的 DLL 文件名不能重复：${base}。`)
      dllNames.add(base)
    }
  }
  const manifestSize = utf8.encode(JSON.stringify(project.manifest)).length
  if (manifestSize > 2 * MiB) report('manifest.size', '/manifest', '请将 manifest.json 缩减至 2 MiB 以内。')
  add('manifest.json', '/manifest', manifestSize)
  for (const [name, source] of Object.entries(project.sources)) {
    add(name, '/sources/' + pointer(name), utf8.encode(source).length)
  }
  project.assets.forEach((name, i) => add(name, '/assets/' + i, 0))
  if (dllNames.size > 64) report('runtime.dllCount', '/runtime/assembly', 'runtime/ 下最多放置 64 个 DLL。')
  if (sizes.size > 4096 || bytes > 128 * MiB || directoryBytes > 2 * MiB) {
    report('package.limit', '/assets', '请精简包内文件：最多 4096 项，解压后不超过 128 MiB，ZIP 目录不超过 2 MiB。')
  }

  return (value: unknown, path: string, kind: 'script' | 'icon' | 'assembly') => {
    const name = text(value).replaceAll('\\', '/')
    const limit = { script: 4, icon: 8, assembly: 64 }[kind]
    const label = { script: '脚本', icon: '图标', assembly: '程序集' }[kind]
    const size = sizes.get(folded(name))
    if (!safePath(name)) report('file.path', path, `请填写${label}的包内相对路径，不能使用绝对路径、.. 或保留文件名。`)
    else if (kind === 'assembly' && !dll.test(name)) report('runtime.assembly', path, '程序集必须是 runtime/ 目录下的 .dll 文件。')
    else if (size === undefined && kind === 'assembly' && Object.keys(project.sources).some(p => /\.cs$/i.test(p))) {
      report('file.missing', path, `尚未生成程序集「${name}」，请在打包时启用原生构建或添加 DLL。`, 'warning')
    } else if (size === undefined) report('file.missing', path, `找不到${label}「${name}」，请添加文件或修改路径。`)
    else if (size > limit * MiB) report('file.size', path, `${label}「${name}」不能超过 ${limit} MiB。`)
  }
}

// CoreServices.SupportedCapabilities and EventLoader.MissingCapability (v2.1).
const supported = new Set([
  'storage.v2', 'objects.v1', 'storage.lossless-placeholder', 'storage.clipboard-cross-chart',
  'trust.sha256-immutable', 'control.arbitrator', 'judgment.interceptor', 'editor.structural-ops',
  'editor.ugui-slot', 'export.asset-provider', 'migration.v2', 'runtime.hybrid',
  'runtime.stable-floor-order', 'camera.pass-stages',
])

function capabilities(value: unknown, tier: string, report: Report) {
  if (value === undefined) return
  if (!object(value)) return report('capabilities', '/capabilities', '请用对象声明 required 和 optional 能力列表。')
  const seen = new Set<string>()
  for (const [key, list] of Object.entries(value)) {
    const path = '/capabilities/' + pointer(key)
    if ((key !== 'required' && key !== 'optional') || !Array.isArray(list)) {
      report('capabilities.list', path, '仅支持 required 和 optional，值须为字符串数组。')
      continue
    }
    list.forEach((name, i) => {
      const at = `${path}/${i}`
      if (!text(name) || text(name) !== name || name.length > 128) {
        return report('capabilities.name', at, '能力名称须为 1 到 128 个字符的字符串，首尾不能有空白。')
      }
      const keyName = folded(name)
      if (seen.has(keyName)) return report('capabilities.duplicate', at, `「${name}」已声明，请仅保留一次（不区分大小写）。`)
      seen.add(keyName)
      if (keyName === folded('scope.export-only')) {
        return report('capabilities.runtimeOnly', at, 'scope.export-only 是运行时只读导出握手能力，不能写进 manifest 的 required 或 optional。')
      }
      if (key === 'optional') return
      const id = name.toLowerCase()
      if (!supported.has(id)) report('capabilities.unsupported', at, `PEV 2.1 不支持「${name}」，请核对名称或移入 optional。`)
      else if (tier === 'script' && !id.startsWith('storage.') && id !== 'runtime.stable-floor-order') {
        report('capabilities.script', at, '脚本包仅能要求受支持的 storage.* 或 runtime.stable-floor-order 能力。')
      } else if (/^(editor|export)\./.test(id)) {
        report('capabilities.editor', at, '此能力仅在编辑器可用。若需在游戏中激活，请移入 optional。', 'warning')
      }
    })
  }
  if (seen.size > 128) report('capabilities.count', '/capabilities', '必需和可选能力合计不能超过 128 项。')
}

function localized(value: unknown, path: string, report: Report) {
  if (value === undefined || text(value)) return
  if (!object(value) || !Object.keys(value).length) {
    return report('locale', path, '请填写非空文字或语言映射，例如 {"zh-CN":"强度"}。')
  }
  for (const [locale, caption] of Object.entries(value)) {
    if (!locale.trim() || !text(caption)) report('locale.text', path + '/' + pointer(locale), '语言名称和译文均须为非空字符串。')
  }
}

function namedEntries(value: unknown, path: string, report: Report) {
  const names = new Set<string>()
  objects(value, path, report, (item, at) => {
    const name = text(item.name)
    if (!name || names.has(name)) report('name', at + '/name', '请填写非空且不重复的名称。')
    names.add(name)
    if (item.default !== undefined && typeof item.default !== 'boolean') report('boolean', at + '/default', '默认值须为 true 或 false。')
    if (path === '/settings' && item.type !== undefined && item.type !== 'Bool') {
      report('setting.type', at + '/type', '全局设置仅支持 Bool。')
    }
    localized(item.label, at + '/label', report)
  })
}

function options(param: Fields, path: string, choice: boolean, report: Report) {
  const keys = new Set<string>()
  if (!choice && param.options === undefined) return keys
  const list = param.options
  if (!Array.isArray(list) || (choice && (!list.length || list.length > 64))) {
    report('choice.options', path + '/options', choice ? 'Choice 需要 1 到 64 个选项。' : '选项须为数组。')
    return keys
  }
  list.forEach((option, i) => {
    const at = `${path}/options/${i}`
    // ParseParam trims object values, but preserves bare string keys verbatim.
    const key = object(option) ? text(option.value) : typeof option === 'string' ? option : ''
    const target = object(option) ? at + '/value' : at
    if (object(option)) localized(option.label, at + '/label', report)
    if (!key || (choice && (key === 'value__' || !/^[A-Za-z_][A-Za-z0-9_]{0,63}$/.test(key)))) {
      report('choice.key', target, '请用字母或下划线开头，只含英文字母、数字和下划线，最多 64 个字符，不能为 value__。')
    } else if (keys.has(key)) report('choice.duplicate', target, `选项「${key}」重复，请为每项指定不同的值。`)
    else keys.add(key)
  })
  if (choice && (typeof param.default !== 'string' || !keys.has(param.default))) {
    report('choice.default', path + '/default', '请选择一个已有选项的值作为默认值，大小写须完全一致。')
  }
  return keys
}

const color = (v: unknown) => typeof v === 'string' && /^#?[a-f0-9]{6}(?:[a-f0-9]{2})?$/i.test(v)
const strings = new Set(['File', 'String', 'LongString', 'Text'])
// Core accepts Rating defaults that Convert.ToInt32(double) can round into Int32.
const ratingDefault = (v: unknown): v is number => finite(v) && v >= -2147483648.5 && v < 2147483647.5

type HostEnum = { name: string; members: Record<string, string> }
// Core's unqualified simple-name scan depends on runtime assembly order and can hit
// non-enum types first (e.g. System.Type). Only stable, well-known host simple names
// are accepted unqualified; everything else must be namespace/assembly qualified.
const knownSimpleEnums = new Set(['DecPlacementType', 'LevelEventType', 'TileRelativeTo', 'DayOfWeek'])
// The catalog is derived from the user's local game installation and is never bundled,
// committed or discovered automatically. Only an explicit local JSON path is accepted:
// the `hostEnumsPath` option, or the PEV_HOST_ENUMS_PATH environment variable.
type EnumCatalog =
  | { ok: true; entries: [string, HostEnum][] }
  | { ok: false; reason: 'unset' | 'unavailable'; detail?: string }
let enumCatalogCache: { path: string; mtimeMs: number; size: number; result: EnumCatalog } | null = null

function loadEnumCatalog(explicitPath?: string): EnumCatalog {
  const configured = (explicitPath ?? process.env.PEV_HOST_ENUMS_PATH ?? '').trim()
  if (!configured) return { ok: false, reason: 'unset' }
  let mtimeMs = 0, size = 0
  try {
    const info = statSync(configured)
    mtimeMs = info.mtimeMs
    size = info.size
  } catch {
    return { ok: false, reason: 'unavailable', detail: '文件不存在或不可读' }
  }
  if (enumCatalogCache && enumCatalogCache.path === configured &&
      enumCatalogCache.mtimeMs === mtimeMs && enumCatalogCache.size === size) {
    return enumCatalogCache.result
  }
  let result: EnumCatalog
  try {
    const text = readFileSync(configured, 'utf8')
    const parsed = JSON.parse(text) as { format?: string; enums?: Record<string, HostEnum>;
      source?: { enumCount?: number; assembliesScanned?: number } }
    if (parsed.format !== 'pev-host-enums-v1' || !parsed.enums || !parsed.source ||
        parsed.source.enumCount !== Object.keys(parsed.enums).length ||
        !Number.isInteger(parsed.source.assembliesScanned)) throw new Error('invalid host enum catalog')
    result = { ok: true, entries: Object.entries(parsed.enums) }
  } catch (error) {
    const detail = error instanceof SyntaxError ? 'JSON 解析失败'
      : error instanceof Error ? error.message : '读取失败'
    result = { ok: false, reason: 'unavailable', detail }
  }
  enumCatalogCache = { path: configured, mtimeMs, size, result }
  return result
}

type ResolvedHostEnum = { name: string; members: Record<string, string> }
// Mirrors EventManifest.ResolveEnumType against the r152 host catalog: built-in aliases
// never fall through to a global same-named scan; otherwise exact full names, then
// simple-name scans only for unqualified names without a dot.
function resolveHostEnum(declared: string, entries: [string, HostEnum][]): ResolvedHostEnum | undefined {
  const raw = declared.trim()
  if (!raw) return undefined
  const comma = raw.indexOf(',')
  const typeName = (comma >= 0 ? raw.slice(0, comma) : raw).trim()
  const assemblyName = comma >= 0 ? raw.slice(comma + 1).split(',')[0].trim() : ''
  if (!typeName) return undefined
  const assemblyOf = (key: string) => key.slice(0, key.indexOf(':'))
  const fullNameOf = (key: string) => key.slice(key.indexOf(':') + 1)
  const same = (a: string, b: string) => a.toLowerCase() === b.toLowerCase()
  if (typeName === 'Ease' || typeName === 'ParticleArcMode') {
    const aliasAssembly = typeName === 'Ease' ? 'DOTween' : 'UnityEngine.ParticleSystemModule'
    const aliasFull = typeName === 'Ease' ? 'DG.Tweening.Ease' : 'UnityEngine.ParticleSystemShapeMultiModeValue'
    if (!assemblyName || same(assemblyName, aliasAssembly)) {
      const exact = entries.find(([key]) => key === aliasAssembly + ':' + aliasFull)
      if (exact) return exact[1]
    }
    if (assemblyName) {
      const exact = entries.find(([key]) => same(key, assemblyName + ':' + aliasFull))
      return exact?.[1]
    }
    return entries.find(([key]) => fullNameOf(key) === aliasFull)?.[1]
  }
  const candidates = assemblyName ? entries.filter(([key]) => same(assemblyOf(key), assemblyName)) : entries
  const direct = candidates.filter(([key]) => fullNameOf(key) === typeName)
  if (direct.length === 1) return direct[0][1]
  if (direct.length > 1) return undefined
  if (!typeName.includes('.') && (assemblyName || knownSimpleEnums.has(typeName))) {
    const simple = candidates.filter(([, info]) => info.name === typeName)
    return simple.length === 1 ? simple[0][1] : undefined
  }
  return undefined
}

function defaults(p: Fields, type: string, path: string, report: Report, enumPath?: string) {
  const { min, max, default: value } = p
  const enumName = type.startsWith('Enum:') ? type.slice(5).trim() : ''
  let enumSpec: ResolvedHostEnum | undefined
  if (enumName) {
    const catalog = loadEnumCatalog(enumPath)
    if (!catalog.ok) {
      const reason = catalog.reason === 'unset'
        ? '未显式配置本地宿主枚举目录；请用 tools/HostEnumCatalog 从本机游戏生成目录，并通过环境变量 PEV_HOST_ENUMS_PATH 指定该 JSON 文件'
        : `本地宿主枚举目录不可用（${catalog.detail}）；请用 tools/HostEnumCatalog 重新生成并通过 PEV_HOST_ENUMS_PATH 指定该 JSON 文件`
      report('param.enumUnavailable', path + '/type', `无法校验 Enum 类型「${enumName}」：${reason}。未配置时不会自动搜索仓库或安装目录。`)
    } else {
      enumSpec = resolveHostEnum(enumName, catalog.entries)
      if (!enumSpec) {
        report('param.enumType', path + '/type', `无法在宿主枚举目录中解析「${enumName}」；请使用真实宿主枚举（如 Ease、DecPlacementType、LevelEventType）或程序集限定名。`)
      }
    }
  }
  const integralBounds = type === 'Int' || type === 'Rating' || type === 'Tile'
  const singleBounds = type === 'Float' || type === 'FloatPair'
  const boundsAllowed = integralBounds || singleBounds
  const validBound = (v: unknown): v is number => integralBounds ? int32(v) : singleBounds && finite(v)
  for (const [key, bound] of [['min', min], ['max', max]] as const) {
    if (bound == null) continue
    if (!boundsAllowed) report('param.bound', path + '/' + key, `${type} 不支持 ${key}；原生边界仅适用于 Int/Rating/Tile（32 位整数）和 Float/FloatPair（有限数值）。`)
    else if (!validBound(bound)) report('param.bound', path + '/' + key, integralBounds ? `${key} 须为 32 位整数。` : `${key} 须为有限数值。`)
  }
  const reversed = boundsAllowed && validBound(min) && validBound(max) && min > max
  if (reversed) report('param.range', path + '/min', '最小值不能大于最大值，请调整 min 或 max。')

  const fileKey = p.fileKind != null ? 'fileKind' : 'fileType'
  const file = p[fileKey]
  if (file !== undefined && (!text(file) || !strings.has(type))) {
    report('param.fileKind', path + '/' + fileKey, '文件类别须为非空字符串，请配合 File、String 或 LongString 参数使用。')
  }
  const at = path + '/default'
  const invalid = (format: string) => report('param.default', at, `${type} 的默认值须为${format}。`)
  if (value == null) {
    if (type === 'FloatPair') invalid('两个有限数值组成的数组，如 [0, 0]')
    else if (enumSpec && !Object.values(enumSpec.members).some(v => v === '0')) {
      report('param.default', at, `${type} 没有 0 值成员，必须明确填写已定义的成员名或整数值。`)
    }
    return
  }
  if (type === 'Float' || type === 'Int' || type === 'Rating') {
    const ok = type === 'Int' ? int32(value) : type === 'Rating' ? ratingDefault(value) : finite(value)
    const expected = type === 'Int' ? '32 位整数' : type === 'Rating' ? '可转换为 32 位整数的有限数值' : '有限数值'
    if (!ok) invalid(expected)
    else if (typeof value === 'number' && !reversed &&
      ((validBound(min) && value < min) || (validBound(max) && value > max))) {
      report('param.range', at, `默认值 ${value} 超出范围，请设为 ${validBound(min) ? min : '−∞'} 到 ${validBound(max) ? max : '+∞'} 之间的值。`)
    }
  } else if (strings.has(type)) {
    if (typeof value !== 'string') invalid('字符串')
    else if ((type === 'File' || text(file)) && value && (!safePath(value) || /^(?:(?:main|sub[1-9]\d*)\.adofai|[^/\\]*\.event)$/i.test(value))) {
      report('param.file', at, '请填写相对于谱面目录的安全文件路径或留空，不能使用谱面或事件包的保留名称。')
    }
  } else if (type === 'Bool' && typeof value !== 'boolean') invalid('true 或 false')
  else if (type === 'Color' && !color(value)) invalid('6 或 8 位十六进制颜色，例如 ffb347')
  else if (type === 'Vector2' || type === 'FloatPair') {
    if (!Array.isArray(value) || value.length !== 2 || !value.every(finite)) invalid('两个有限数值组成的数组，如 [0, 0]')
  } else if (type === 'Tile') {
    if (!Array.isArray(value) || value.length !== 2 || !int32(value[0]) || typeof value[1] !== 'string' ||
        !/^(Start|ThisTile|End)$/.test(value[1])) invalid('[整数偏移量, "Start"、"ThisTile" 或 "End"]')
  } else if (type.startsWith('Enum:') && enumSpec) {
    if (typeof value === 'string') {
      if (!Object.prototype.hasOwnProperty.call(enumSpec.members, value)) {
        invalid(`${enumSpec.name} 的精确成员名`)
      }
    } else if (typeof value === 'number' && Number.isSafeInteger(value)) {
      const wanted = BigInt(value)
      if (!Object.values(enumSpec.members).some(member => {
        try { return BigInt(member) === wanted } catch { return false }
      })) invalid(`${enumSpec.name} 的已定义整型值`)
    } else {
      invalid(`${enumSpec.name} 的精确成员名或整数值`)
    }
  }
}

const reserved = new Set(['eventtype', 'floor', 'active', 'visible', 'locked', 'selecttarget'])
// Exact r152 LevelEditorProperties field sets for the four decoration families.
// A showIf/hideIf reference to an undeclared native field is only valid if that family
// actually owns the property; otherwise host ValueMatch's propertiesInfo[key] throws.
const nativeFields: Record<string, Set<string>> = {
  AddDecoration: new Set([
    'position', 'relativeTo', 'pivotOffset', 'rotation', 'lockRotation', 'scale', 'lockScale',
    'tile', 'color', 'opacity', 'depth', 'parallax', 'parallaxOffset', 'tag', 'hitbox',
    'hitboxEventTag', 'failHitboxType', 'failHitboxScale', 'failHitboxOffset', 'failHitboxRotation',
  ]),
  AddText: new Set([
    'position', 'relativeTo', 'pivotOffset', 'rotation', 'lockRotation', 'scale', 'lockScale',
    'color', 'opacity', 'depth', 'parallax', 'parallaxOffset', 'tag',
  ]),
  AddParticle: new Set([
    'position', 'relativeTo', 'pivotOffset', 'rotation', 'lockRotation', 'scale', 'lockScale',
    'color', 'depth', 'parallax', 'parallaxOffset', 'tag',
  ]),
  AddObject: new Set([
    'position', 'relativeTo', 'pivotOffset', 'rotation', 'lockRotation', 'scale', 'lockScale',
    'depth', 'parallax', 'parallaxOffset', 'tag',
  ]),
}
// Native carrier fields whose host ValueMatch branch calls Convert.ToInt32/ToSingle.
const nativeConditionTypes: Record<string, string> = {
  rotation: 'Float', opacity: 'Float', depth: 'Int', failHitboxRotation: 'Float',
}

type Parameter = { type: string; keys: Set<string> }

const conditionText = (v: unknown) => typeof v === 'string' ? v
  : typeof v === 'boolean' ? (v ? 'true' : 'false')
  : typeof v === 'number' && Number.isFinite(v) ? String(v) : ''
const conditionInt = (v: unknown) => {
  const s = conditionText(v).trim()
  return /^[+-]?\d+$/.test(s) && int32(Number(s))
}
const conditionFloat = (v: unknown) => {
  const s = conditionText(v).trim()
  return /^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?$/.test(s) && finite(Number(s))
}

function conditions(p: Fields, path: string, params: Map<string, Parameter>, family: string, report: Report) {
  const familyFields = family ? nativeFields[family] : undefined
  for (const key of ['showIf', 'hideIf']) {
    const pairs = p[key]
    const at = path + '/' + key
    if (pairs === undefined || pairs === null) continue
    if (!Array.isArray(pairs) || pairs.length % 2) {
      report('condition.pairs', at, `${key} 须按参数名、比较值成对填写，例如 ["enabled", true]。`)
      continue
    }
    for (let i = 0; i < pairs.length; i += 2) {
      const name = pairs[i], value = pairs[i + 1]
      const ref = params.get(name)
      if (!ref && !(familyFields?.has(name))) {
        report('condition.ref', `${at}/${i}`, `请引用当前事件中已有的参数，找不到「${text(name)}」。`)
      } else if (name === text(p.name)) {
        report('condition.self', `${at}/${i}`, '参数依赖自身的值，隐藏后可能无法再次显示。', 'warning')
      }
      const target = `${at}/${i + 1}`
      if (typeof value !== 'string' && typeof value !== 'boolean' && !Number.isFinite(value)) {
        report('condition.value', target, '比较值须为字符串、布尔值或有限数值。')
      } else if (ref?.type === 'Choice' && ![...ref.keys].some(k => k.toLowerCase() === String(value).toLowerCase())) {
        report('condition.choice', target, `请填写「${name}」中已有的选项值。`)
      } else if (ref?.type === 'Int' || ref?.type === 'Rating') {
        if (!conditionInt(value)) report('condition.int', target, `「${name}」是 ${ref.type} 参数，比较值须为 32 位整数字符串。`)
      } else if (ref?.type === 'Float') {
        if (!conditionFloat(value)) report('condition.float', target, `「${name}」是 Float 参数，比较值须为有限数值字符串。`)
      } else if (ref?.type === 'Bool' && !/^(true|false|Enabled)$/.test(conditionText(value))) {
        report('condition.bool', target, `「${name}」是布尔参数，请与 true 或 false 比较。`)
      } else if (!ref && familyFields?.has(name)) {
        const nativeType = nativeConditionTypes[name]
        if (nativeType === 'Int' && !conditionInt(value)) {
          report('condition.int', target, `原生字段「${name}」比较值须为 32 位整数。`)
        } else if (nativeType === 'Float' && !conditionFloat(value)) {
          report('condition.float', target, `原生字段「${name}」比较值须为有限数值。`)
        }
      }
    }
  }
}

const knownTypes = new Set([...strings, 'Float', 'Rating', 'Int', 'Bool', 'Color', 'Vector2', 'FloatPair', 'Tile', 'Choice', 'Note'])

function parameters(value: unknown, path: string, family: string, report: Report, enumPath?: string) {
  const decoration = family !== ''
  const params = new Map<string, Parameter>()
  const entries: [Fields, string][] = []
  objects(value, path, report, (p, at) => {
    entries.push([p, at])
    const name = text(p.name), type = text(p.type)
    const lower = name.toLowerCase()
    if (!name || control.test(name)) report('param.name', at + '/name', '请填写不含控制字符的参数名。')
    else if (params.has(name)) report('param.duplicate', at + '/name', `当前事件已有参数「${name}」，请改名。`)
    else if (reserved.has(lower) || lower.startsWith('__pev') ||
      (decoration && (lower === 'decorationimage' || lower === 'maskingtarget'))) {
      report('param.reserved', at + '/name', `「${name}」由宿主保留，请换一个参数名。`)
    }
    const required = name === 'tag' ? 'String' : !decoration && name === 'angleOffset' ? 'Float' : undefined
    if (required && type !== required) report('param.hostType', at + '/type', `「${name}」须使用 ${required} 类型。`)
    else if (!type || (type.startsWith('Enum:') && !type.slice(5).trim())) {
      report('param.type', at + '/type', '请填写参数类型，例如 Float、Choice 或 Enum:Ease。')
    } else if (!knownTypes.has(type) && !type.startsWith('Enum:')) {
      report('param.unknown', at + '/type', `「${type}」不是可用的参数类型；仅支持文档列出的类型与 Enum:<Name>（Text 为 LongString 的旧别名）。`)
    }
    if (p.order != null && !int32(p.order)) report('param.order', at + '/order', '排序值须为 32 位整数。')
    if (p.hidden != null && typeof p.hidden !== 'boolean') report('boolean', at + '/hidden', 'hidden 须为 true 或 false。')
    for (const key of ['unit', 'group'] as const) {
      if (p[key] != null && typeof p[key] !== 'string') report('param.string', at + '/' + key, `${key} 须为字符串，不能是对象、数组或数字。`)
    }
    localized(p.label, at + '/label', report)
    if (type === 'Note') {
      const field = p.text === undefined ? 'note' : 'text'
      if (p[field] === undefined) report('param.note', at + '/text', '请填写 Note 的说明文字。', 'warning')
      else localized(p[field], at + '/' + field, report)
    }
    defaults(p, type, at, report, enumPath)
    const keys = options(p, at, type === 'Choice', report)
    if (name) params.set(name, { type, keys })
  })
  // Conditions may refer to a parameter declared later in the same event.
  for (const [p, at] of entries) conditions(p, at, params, family, report)
}

function decorationFields(value: unknown, path: string, report: Report) {
  if (value === undefined) return
  if (!object(value)) return report('decoration', path, '请用对象填写装饰属性。')
  if (value.nativeType !== undefined && !['AddDecoration', 'AddParticle', 'AddText', 'AddObject'].includes(String(value.nativeType))) {
    report('decoration.nativeType', path + '/nativeType', 'nativeType 只能是 AddDecoration、AddParticle、AddText 或 AddObject。')
  }
  if (supplied(value.defaultTag)) {
    report('decoration.defaultTag', path + '/defaultTag', '装饰的默认标签必须为空字符串，请移除此项或填入 ""。')
  }
  if (supplied(value.defaultColor) && !color(value.defaultColor)) {
    report('decoration.color', path + '/defaultColor', '默认颜色须为 6 或 8 位十六进制颜色。')
  }
  if (value.hideNative !== undefined && (!Array.isArray(value.hideNative) || value.hideNative.some(v => !text(v)))) {
    report('decoration.hideNative', path + '/hideNative', '请用字符串数组列出需隐藏的原生属性名。')
  }
  localized(value.listName, path + '/listName', report)
}

const invalidId = /[\s/\\:]/

function eventFields(event: Fields, path: string, ids: Set<string>, markers: Set<string>, report: Report, enumPath?: string) {
  const id = text(event.id)
  const kind = event.kind === undefined ? 'action' : text(event.kind).toLowerCase()
  const decoration = kind === 'decoration'
  if (!id || id === 'pev.missing' || invalidId.test(id) || control.test(id)) {
    report('event.id', path + '/id', '请填写事件 ID，不能使用 pev.missing、空白、控制字符、斜杠、反斜杠或冒号。')
  } else if (ids.has(id)) report('event.duplicate', path + '/id', `事件 ID「${id}」重复，请改名。`)
  else if (decoration && markers.has(folded(id))) {
    report('decoration.duplicate', path + '/id', '装饰标记不区分大小写，请换一个不同的事件 ID。')
  }
  ids.add(id)
  if (decoration) markers.add(folded(id))
  else if (kind !== 'action') report('event.kind', path + '/kind', '事件类型须为 action 或 decoration。')
  if (event.preferredSlot !== undefined && (!int32(event.preferredSlot) || event.preferredSlot < 1)) {
    report('event.slot', path + '/preferredSlot', '首选位置须为 1 到 2147483647 的整数。')
  }
  if (event.allowFirstFloor !== undefined && typeof event.allowFirstFloor !== 'boolean') {
    report('boolean', path + '/allowFirstFloor', 'allowFirstFloor 须为 true 或 false。')
  }
  localized(event.name, path + '/name', report)
  decorationFields(event.decoration, path + '/decoration', report)
  namedEntries(event.groups, path + '/groups', report)
  const deco = object(event.decoration) ? event.decoration : undefined
  const family = decoration
    ? (deco && typeof deco.nativeType === 'string' && Object.prototype.hasOwnProperty.call(nativeFields, deco.nativeType)
      ? deco.nativeType : 'AddDecoration')
    : ''
  parameters(event.params, path + '/params', family, report, enumPath)
}

/** Validate authored data without compiling graphs or running package code. */
export function validate(project: Project, options: { hostEnumsPath?: string } = {}): Diagnostic[] {
  const diagnostics: Diagnostic[] = []
  const report: Report = (code, path, message, severity = 'error') => {
    diagnostics.push({ code, severity, path, message })
  }
  const enumPath = options.hostEnumsPath
  const m = project.manifest
  if (!object(m)) {
    report('manifest', '/manifest', 'manifest.json 须为对象。')
    return diagnostics
  }
  if (m.schema !== 2) report('schema', '/schema', '请将 schema 设为数字 2。')
  const pkg = text(m.packageId === undefined ? m.id : m.packageId)
  if (!pkg || pkg === '.' || pkg.includes('..') || invalidId.test(pkg) || control.test(pkg) || /[*?"<>|]/.test(pkg)) {
    report('package.id', '/packageId', '请填写合法的包 ID，不能用单独的点、连续两点、空白、控制字符或文件名禁用字符。')
  }
  if (!text(m.version)) report('version', '/version', '请填写非空的版本字符串，例如 1.0.0。')
  if (m.runtime !== undefined && !object(m.runtime)) report('runtime', '/runtime', '请用对象填写运行时配置。')
  const runtime = object(m.runtime) ? m.runtime : {}
  const tier = runtime.tier === undefined ? 'script' : text(runtime.tier).toLowerCase()
  const native = tier === 'native' || tier === 'hybrid'
  const resource = packageFiles(project, native, report)
  if ((!native && tier !== 'script') || (runtime.tier !== undefined && runtime.tier !== text(runtime.tier))) {
    report('runtime.tier', '/runtime/tier', '运行时须为 script、native 或 hybrid，首尾不要留空白。')
  }
  if (native) {
    resource(runtime.assembly, '/runtime/assembly', 'assembly')
    if (!text(runtime.entryType)) report('runtime.entryType', '/runtime/entryType', '请填写原生入口类的完整名称（含命名空间）。')
  }
  capabilities(m.capabilities, tier, report)
  namedEntries(m.settings, '/settings', report)

  const ids = new Set<string>(), markers = new Set<string>()
  const list = m.events
  const events = list === undefined || Array.isArray(list) ? eventsOf(project) : list
  const multi = Array.isArray(list) && list.length > 0
  if (multi) localized(m.name, '/name', report)
  if (multi && list.length > 4096) report('events.count', '/events', '一个包最多包含 4096 个事件。')
  let generated = false, needsDefault = false, inheritsIcon = false
  objects(events, '/events', report, (event, at) => {
    eventFields(event, at, ids, markers, report, enumPath)
    if (supplied(event.icon)) resource(event.icon, at + '/icon', 'icon')
    else inheritsIcon = true
    if (typeof event.id === 'string' && Object.hasOwn(project.graphs, event.id)) generated = true
    else if (supplied(event.script)) resource(event.script, at + '/script', 'script')
    else needsDefault = true
  })
  if (multi && inheritsIcon && supplied(m.icon)) resource(m.icon, '/icon', 'icon')
  // Without a generated entry the packer requires a package default even if every event overrides it.
  if ((tier === 'script' || tier === 'hybrid') && (!generated || needsDefault)) {
    resource(runtime.script, '/runtime/script', 'script')
  }
  return diagnostics
}
