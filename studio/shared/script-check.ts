import type { Diagnostic } from './model.js'
import {
  CONTROL_KEYS,
  NATIVE_ACTIONS,
  SCRIPT_CALLBACKS,
  SCRIPT_SIGNATURES,
} from './spec.js'

type TokenKind = 'ident' | 'string' | 'punct' | 'number' | 'other'
interface Token {
  kind: TokenKind
  value: string
  line: number
}

const VALID_TOP_FUNCTIONS = new Set<string>()
const VALID_NAMESPACES = new Map<string, Set<string>>()

for (const sig of SCRIPT_SIGNATURES) {
  const path = sig.slice(0, sig.indexOf('(')).split('.')
  if (path[0] !== 'pev') continue
  if (path.length === 2) VALID_TOP_FUNCTIONS.add(path[1])
  else if (path.length === 3) {
    let members = VALID_NAMESPACES.get(path[1])
    if (!members) VALID_NAMESPACES.set(path[1], members = new Set())
    members.add(path[2])
  }
}

const FUNCTION_PROPS = new Set(['call', 'apply', 'bind', 'length', 'name', 'toString'])
const KNOWN_CONTROL_KEYS = new Set(CONTROL_KEYS.map(k => k.key))
const NATIVE_CONTROL_PREFIXES = new Set(CONTROL_KEYS.map(k => k.key.split('.')[0]))
const CALLBACK_NAMES = new Set(SCRIPT_CALLBACKS.map(c => c.name))
const CALLBACK_LOWER = new Map(SCRIPT_CALLBACKS.map(c => [c.name.toLowerCase(), c.name]))
const COMMON_CALLBACK_MISTAKES: Record<string, string> = {
  onframeupdate: 'onUpdate',
  onsessionstart: 'onStart',
  oncompilechart: 'onCompile',
  onpausechanged: 'onPause',
  oninit: 'onStart',
  onrestart: 'onRewind',
  onreset: 'onRewind',
  ondestroy: 'onDispose',
}

const NATIVE_LIVE_TYPES = new Set(NATIVE_ACTIONS.filter(a => a.livePhase).map(a => a.type))
const NATIVE_COMPILE_TYPES = new Set(NATIVE_ACTIONS.filter(a => a.compilePhase).map(a => a.type))
const NATIVE_ACTION_MAP = new Map(NATIVE_ACTIONS.map(a => [a.type, a]))

// Keywords that can precede a regex literal rather than a division operator.
const REGEX_PRECEDING_KEYWORDS = new Set([
  'return', 'throw', 'case', 'in', 'of', 'typeof', 'void', 'delete', 'new', 'yield', 'await', 'else', 'do',
])

const isIdentStart = (c: string) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c === '_' || c === '$'
const isIdentPart = (c: string) => isIdentStart(c) || (c >= '0' && c <= '9')

function canStartRegex(prev: Token | undefined): boolean {
  if (!prev) return true
  if (prev.kind === 'ident') return REGEX_PRECEDING_KEYWORDS.has(prev.value)
  if (prev.kind === 'number' || prev.kind === 'string') return false
  if (prev.kind === 'punct') return prev.value !== ')' && prev.value !== ']' && prev.value !== '}'
  return true
}

function unescapeStringLiteral(raw: string): string {
  let out = ''
  for (let i = 0; i < raw.length; i++) {
    const ch = raw[i]
    if (ch !== '\\' || i + 1 >= raw.length) {
      out += ch
      continue
    }
    const next = raw[++i]
    switch (next) {
      case 'n': out += '\n'; break
      case 'r': out += '\r'; break
      case 't': out += '\t'; break
      case '\\': out += '\\'; break
      case "'": out += "'"; break
      case '"': out += '"'; break
      default: out += next; break
    }
  }
  return out
}

/**
 * Pure lexical JS tokenizer (zero execution). Correctly skips comments, strings,
 * regex literals, and tracks `${...}` expressions inside template literals.
 */
function tokenize(source: string): Token[] {
  const tokens: Token[] = []
  let i = 0
  let line = 1
  const len = source.length
  const templateBraceDepth: number[] = []
  let braceDepth = 0

  while (i < len) {
    const ch = source[i]
    if (ch === '\n') { line++; i++; continue }
    if (ch === '\r' || ch === ' ' || ch === '\t' || ch === '\f' || ch === '\v' || ch === '\uFEFF') { i++; continue }

    // Line comment
    if (ch === '/' && source[i + 1] === '/') {
      i += 2
      while (i < len && source[i] !== '\n') i++
      continue
    }
    // Block comment
    if (ch === '/' && source[i + 1] === '*') {
      i += 2
      while (i < len && !(source[i] === '*' && source[i + 1] === '/')) {
        if (source[i] === '\n') line++
        i++
      }
      i += 2
      continue
    }
    // String literal
    if (ch === "'" || ch === '"') {
      const quote = ch
      const startLine = line
      i++
      let body = ''
      while (i < len && source[i] !== quote) {
        if (source[i] === '\\' && i + 1 < len) {
          if (source[i + 1] === '\n') line++
          body += source[i] + source[i + 1]
          i += 2
          continue
        }
        if (source[i] === '\n') { line++; break }
        body += source[i++]
      }
      if (i < len && source[i] === quote) i++
      tokens.push({ kind: 'string', value: unescapeStringLiteral(body), line: startLine })
      continue
    }
    // Template literal (plain or start of interpolated chunk)
    if (ch === '`') {
      const startLine = line
      i++
      let body = ''
      let hasExpr = false
      while (i < len && source[i] !== '`') {
        if (source[i] === '\\' && i + 1 < len) {
          if (source[i + 1] === '\n') line++
          body += source[i] + source[i + 1]
          i += 2
          continue
        }
        if (source[i] === '$' && source[i + 1] === '{') {
          hasExpr = true
          templateBraceDepth.push(braceDepth)
          braceDepth++
          i += 2
          tokens.push({ kind: 'other', value: '`', line: startLine })
          tokens.push({ kind: 'punct', value: '${', line })
          break
        }
        if (source[i] === '\n') line++
        body += source[i++]
      }
      if (!hasExpr) {
        if (i < len && source[i] === '`') i++
        tokens.push({ kind: 'string', value: unescapeStringLiteral(body), line: startLine })
      }
      continue
    }
    // Resume template literal after closing `}` of `${...}`
    if (ch === '}' && templateBraceDepth.length > 0 && braceDepth - 1 === templateBraceDepth[templateBraceDepth.length - 1]) {
      braceDepth--
      templateBraceDepth.pop()
      i++
      tokens.push({ kind: 'punct', value: '}', line })
      while (i < len && source[i] !== '`') {
        if (source[i] === '\\' && i + 1 < len) {
          if (source[i + 1] === '\n') line++
          i += 2
          continue
        }
        if (source[i] === '$' && source[i + 1] === '{') {
          templateBraceDepth.push(braceDepth)
          braceDepth++
          i += 2
          tokens.push({ kind: 'punct', value: '${', line })
          break
        }
        if (source[i] === '\n') line++
        i++
      }
      if (i < len && source[i] === '`') i++
      continue
    }
    // Regex literal
    if (ch === '/' && canStartRegex(tokens[tokens.length - 1])) {
      const startLine = line
      i++
      let inClass = false
      while (i < len) {
        const rc = source[i]
        if (rc === '\\' && i + 1 < len) { i += 2; continue }
        if (rc === '[') { inClass = true; i++; continue }
        if (rc === ']') { inClass = false; i++; continue }
        if (rc === '/' && !inClass) { i++; break }
        if (rc === '\n') { line++; break }
        i++
      }
      while (i < len && isIdentPart(source[i])) i++
      tokens.push({ kind: 'other', value: '/regex/', line: startLine })
      continue
    }
    // Identifier
    if (isIdentStart(ch)) {
      const start = i
      while (i < len && isIdentPart(source[i])) i++
      tokens.push({ kind: 'ident', value: source.slice(start, i), line })
      continue
    }
    // Number
    if ((ch >= '0' && ch <= '9') || (ch === '.' && source[i + 1] >= '0' && source[i + 1] <= '9')) {
      const start = i
      while (i < len && (isIdentPart(source[i]) || source[i] === '.')) i++
      tokens.push({ kind: 'number', value: source.slice(start, i), line })
      continue
    }
    // Optional chaining `?.`
    if (ch === '?' && source[i + 1] === '.' && !(source[i + 2] >= '0' && source[i + 2] <= '9')) {
      tokens.push({ kind: 'punct', value: '?.', line })
      i += 2
      continue
    }
    if (ch === '{') braceDepth++
    else if (ch === '}' && braceDepth > 0) braceDepth--
    tokens.push({ kind: 'punct', value: ch, line })
    i++
  }

  return tokens
}

function splitCallArgs(tokens: Token[], openParenIndex: number): Token[][] | null {
  if (tokens[openParenIndex]?.kind !== 'punct' || tokens[openParenIndex]?.value !== '(') return null
  const args: Token[][] = []
  let current: Token[] = []
  let depth = 1
  for (let i = openParenIndex + 1; i < tokens.length; i++) {
    const t = tokens[i]
    if (t.kind === 'punct') {
      if (t.value === '(' || t.value === '[' || t.value === '{' || t.value === '${') depth++
      else if (t.value === ')' || t.value === ']' || t.value === '}') {
        depth--
        if (depth === 0) {
          if (current.length > 0 || args.length > 0) args.push(current)
          return args
        }
      } else if (t.value === ',' && depth === 1) {
        args.push(current)
        current = []
        continue
      }
    }
    current.push(t)
  }
  return null
}

function extractObjectLiteralKeys(arg: Token[] | undefined): string[] | null {
  if (!arg || arg.length < 2) return null
  if (arg[0].kind !== 'punct' || arg[0].value !== '{') return null
  if (arg[arg.length - 1].kind !== 'punct' || arg[arg.length - 1].value !== '}') return null
  const keys: string[] = []
  let depth = 0
  let expectKey = true
  for (let i = 1; i < arg.length - 1; i++) {
    const t = arg[i]
    if (depth === 0 && expectKey) {
      if ((t.kind === 'ident' || t.kind === 'string') && arg[i + 1]?.kind === 'punct' && arg[i + 1].value === ':') {
        keys.push(t.value)
        expectKey = false
        i++
        continue
      }
      // Shorthand property `{ duration, ease }`
      if (t.kind === 'ident' && (i + 1 === arg.length - 1 || (arg[i + 1]?.kind === 'punct' && arg[i + 1].value === ','))) {
        keys.push(t.value)
        expectKey = false
        continue
      }
      expectKey = false
    }
    if (t.kind === 'punct') {
      if (t.value === '(' || t.value === '[' || t.value === '{' || t.value === '${') depth++
      else if (t.value === ')' || t.value === ']' || t.value === '}') depth--
      else if (t.value === ',' && depth === 0) expectKey = true
    }
  }
  return keys
}

export function isAcceptedNativeProperty(eventType: string, key: string, immediate: boolean): boolean {
  if (eventType === 'SetConditionalEvents') return !immediate && key.endsWith('Tag')
  if (key === 'eventTag' || key === 'angleOffset') return !immediate
  if (key === 'duration' || key === 'ease') return true
  const spec = NATIVE_ACTION_MAP.get(eventType)
  return spec ? spec.properties.includes(key) : false
}

function isPropertyAccess(t: Token | undefined): boolean {
  return t?.kind === 'punct' && (t.value === '.' || t.value === '?.')
}

function isObjectPropertyKey(tokens: Token[], idx: number): boolean {
  const prev = tokens[idx - 1]
  const next = tokens[idx + 1]
  if (next?.kind !== 'punct' || next.value !== ':') return false
  return prev?.kind === 'punct' && (prev.value === '{' || prev.value === ',')
}

/**
 * Pure static JS API linter for PEV 2.1.0 scripts. Never executes user code.
 * Catches nonexistent `pev.*` calls, invalid native action types/properties,
 * suspicious native control key typos, and mistyped lifecycle callback names.
 */
export function lintScript(path: string, source: string): Diagnostic[] {
  const diagnostics: Diagnostic[] = []
  const tokens = tokenize(source)

  let braceDepth = 0
  for (let i = 0; i < tokens.length; i++) {
    const t = tokens[i]
    if (t.kind === 'punct') {
      if (t.value === '{') braceDepth++
      else if (t.value === '}' && braceDepth > 0) braceDepth--
      continue
    }

    // Check top-level lifecycle callback typos: `function onFrameUpdate(...)`
    if (braceDepth === 0 && t.kind === 'ident' && t.value === 'function') {
      const fn = tokens[i + 1]
      if (fn?.kind === 'ident' && /^on[A-Za-z0-9_]+$/.test(fn.value) && !CALLBACK_NAMES.has(fn.value)) {
        const lower = fn.value.toLowerCase()
        const suggestion = CALLBACK_LOWER.get(lower) ?? COMMON_CALLBACK_MISTAKES[lower]
        if (suggestion) {
          diagnostics.push({
            severity: 'warning',
            code: 'JS_CALLBACK_TYPO',
            path,
            message: `第 ${fn.line} 行：顶层回调「${fn.value}」不会被 PEV.Core 2.1.0 调用，是否应为「${suggestion}」？`,
          })
        }
      }
      continue
    }

    // Check standalone `pev` identifier references
    if (t.kind !== 'ident' || t.value !== 'pev') continue
    const prev = tokens[i - 1]
    if (isPropertyAccess(prev) || isObjectPropertyKey(tokens, i)) continue
    if (prev?.kind === 'ident' && (prev.value === 'function' || prev.value === 'var' || prev.value === 'let' || prev.value === 'const')) continue

    const dot1 = tokens[i + 1]
    if (!isPropertyAccess(dot1)) continue
    const member1 = tokens[i + 2]
    if (member1?.kind !== 'ident') continue

    // Case A: top-level pev function (pev.log / pev.clock)
    if (VALID_TOP_FUNCTIONS.has(member1.value)) {
      if (isPropertyAccess(tokens[i + 3]) && tokens[i + 4]?.kind === 'ident' && !FUNCTION_PROPS.has(tokens[i + 4].value)) {
        diagnostics.push({
          severity: 'error',
          code: 'JS_API_UNKNOWN',
          path,
          message: `第 ${member1.line} 行：pev.${member1.value} 是函数而非命名空间，不存在 pev.${member1.value}.${tokens[i + 4].value}。`,
        })
      }
      continue
    }

    // Case B: valid namespace (pev.chart / camera / native / overlay / decoration / audio / controls)
    const nsMethods = VALID_NAMESPACES.get(member1.value)
    if (!nsMethods) {
      diagnostics.push({
        severity: 'error',
        code: 'JS_API_UNKNOWN',
        path,
        message: `第 ${member1.line} 行：PEV.Core 2.1.0 脚本沙箱不存在「pev.${member1.value}」。合法顶层接口为 log、clock 及命名空间 ${[...VALID_NAMESPACES.keys()].join('、')}。`,
      })
      continue
    }

    const afterNs = tokens[i + 3]
    if (afterNs?.kind === 'punct' && afterNs.value === '(') {
      diagnostics.push({
        severity: 'error',
        code: 'JS_API_NOT_CALLABLE',
        path,
        message: `第 ${member1.line} 行：pev.${member1.value} 是命名空间对象，不能直接调用，请调用其方法（${[...nsMethods].join(' / ')}）。`,
      })
      continue
    }

    if (!isPropertyAccess(afterNs)) continue
    const member2 = tokens[i + 4]
    if (member2?.kind !== 'ident') continue

    if (!nsMethods.has(member2.value)) {
      diagnostics.push({
        severity: 'error',
        code: 'JS_API_UNKNOWN',
        path,
        message: `第 ${member2.line} 行：PEV.Core 2.1.0 不存在「pev.${member1.value}.${member2.value}」。合法方法：${[...nsMethods].join('、')}。`,
      })
      continue
    }

    // Validate literal arguments to pev.native.trigger / pev.native.emitCompile / pev.controls.set
    const callParenIdx = i + 5
    if (tokens[callParenIdx]?.kind !== 'punct' || tokens[callParenIdx].value !== '(') continue
    const args = splitCallArgs(tokens, callParenIdx)
    if (!args) continue

    if (member1.value === 'native' && (member2.value === 'trigger' || member2.value === 'emitCompile')) {
      const immediate = member2.value === 'trigger'
      const typeArg = immediate ? args[0] : args[1]
      const propsArg = args[2]
      if (typeArg?.length === 1 && typeArg[0].kind === 'string') {
        const actionType = typeArg[0].value
        const allowed = immediate ? NATIVE_LIVE_TYPES : NATIVE_COMPILE_TYPES
        if (!allowed.has(actionType)) {
          diagnostics.push({
            severity: 'error',
            code: 'JS_NATIVE_ACTION_UNSUPPORTED',
            path,
            message: `第 ${typeArg[0].line} 行：pev.native.${member2.value} 不支持原生事件「${actionType}」。允许列表：${[...allowed].join('、')}。`,
          })
        } else {
          const propKeys = extractObjectLiteralKeys(propsArg)
          if (propKeys) {
            for (const key of propKeys) {
              if (!isAcceptedNativeProperty(actionType, key, immediate)) {
                diagnostics.push({
                  severity: 'error',
                  code: 'JS_NATIVE_PROP_UNSUPPORTED',
                  path,
                  message: `第 ${member2.line} 行：pev.native.${member2.value}("${actionType}") 不接受属性「${key}」${immediate && (key === 'angleOffset' || key === 'eventTag') ? '（仅限 emitCompile 编译阶段）' : ''}。`,
                })
              }
            }
          }
        }
      }
    } else if (member1.value === 'controls' && member2.value === 'set') {
      const keyArg = args[0]
      if (keyArg?.length === 1 && keyArg[0].kind === 'string') {
        const key = keyArg[0].value
        const prefix = key.split('.')[0]
        if (NATIVE_CONTROL_PREFIXES.has(prefix) && !KNOWN_CONTROL_KEYS.has(key)) {
          diagnostics.push({
            severity: 'warning',
            code: 'JS_CONTROL_KEY_UNKNOWN',
            path,
            message: `第 ${keyArg[0].line} 行：控制键「${key}」不在 PEV.Core 2.1.0 内置 ControlKeys 列表中，可能存在拼写错误。内置键：${[...KNOWN_CONTROL_KEYS].join('、')}。`,
          })
        }
      }
    }
  }

  return diagnostics
}
