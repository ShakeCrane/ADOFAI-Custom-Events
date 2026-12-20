import { mkdir, writeFile } from 'node:fs/promises'
import { resolve } from 'node:path'
import { renderCompleteSpecMarkdown, renderLlmsTxt } from '../shared/spec.js'

const repoRoot = resolve(import.meta.dirname, '..', '..')
const docsDir = resolve(repoRoot, 'docs')
await mkdir(docsDir, { recursive: true })

const specPath = resolve(docsDir, 'AI-EVENT-SPEC.md')
const llmsPath = resolve(repoRoot, 'llms.txt')

await writeFile(specPath, renderCompleteSpecMarkdown(), 'utf8')
await writeFile(llmsPath, renderLlmsTxt(), 'utf8')

console.log('Exported:', specPath)
console.log('Exported:', llmsPath)
