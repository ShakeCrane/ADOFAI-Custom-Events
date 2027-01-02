# Documentation, MCP & Localization Governance

This document is the review checklist for PEV's public surface: READMEs, generated specifications, MCP instructions/tool descriptions, the installable agent skill, and localized status/evidence text. It is enforced by the docs audit lane in every blank full audit and by maintainers before any candidate checkpoint.

## 1. Single sources of truth

| Surface | Canonical source | Generated/derived artifacts | Sync rule |
|---|---|---|---|
| Event/manifest/script/native spec | `studio/shared/spec.ts` | `docs/AI-EVENT-SPEC.md`, `llms.txt`, MCP `get_reference`/resources, prompts | Run `npm --prefix studio run docs` after every `spec.ts` change; generated files must match byte-for-byte (LF). |
| MCP protocol | `studio/server/mcp.ts` | bundled `studio/server/mcp.mjs` in Studio ZIP | Instructions and tool descriptions must match the current workflow/skill and never promise removed/unsafe behavior. Tests must cover capability fields and default-deny simulation. |
| Agent workflow | `skills/pev-event-creator/SKILL.md` + `references/` | bundled `PEV.Studio/skills/pev-event-creator/**` | Skill is grilling-first; technical details live in references; keep tool names/schemas/defaults aligned with `mcp.ts`/`spec.ts`. |
| Entry documentation | Four README files | none | Changes to status, quick start, prompt, skill, install, supported versions, or claims update **all four** in the same change. |
| Contract/status | `docs/TRANSLATOR-CONTRACT.md`, `docs/KNOWN-ISSUES.md`, `docs/CONTRACT-CHANGELOG.md`, `CHANGELOG.md`, evidence README | none | Facts/counts/hashes must match actual tree; historical entries are append-only and marked historical when superseded. |
| Host enum catalog | `tools/HostEnumCatalog/Program.cs` + game Managed DLLs | `docs/host-enums.json`, Studio ZIP/bundles | Regenerate from raw CLR metadata; update counts/source/label; license/re-distribution status must be tracked in KNOWN-ISSUES. |

## 2. Four-language synchronization matrix

Supported public locales: **English (`en`), Simplified Chinese (`zh-CN`), Japanese (`ja`), Korean (`ko`)**.

| Artifact | en | zh-CN | ja | ko | Required when |
|---|---|---|---|---|---|
| `README.md` | `README.md` | `README.zh-CN.md` | `README.ja.md` | `README.ko.md` | Any public-facing change: status, prompt, skill install, quick start, feature/limitation claims, tested versions, links. |
| Event/parameter display text | manifest maps | manifest maps | manifest maps | manifest maps | Any authored event/example; at least English + user language, all four when project claims four-language readiness. |
| Skill conversation/output | English | 中文 | 日本語 | 한국어 | Agent replies in user's language; manifest labels in requested locales; terminology follows `references/localization.md`. |
| `KNOWN-ISSUES`/`CHANGELOG`/evidence | English/Chinese mixed (current working language) | — | — | — | Existing practice: update accurate facts in the canonical file; READMEs summarize status in four languages and link to canonical docs. Do not let four READMEs drift from canonical status. |

Rules:

1. Four READMEs must express the same factual claims, same status block (candidate, not released/LTS, old public assets risk if still true), same tested versions (r152 / UMM 0.33.0.0), same prompt behavior, same relative links (localized labels allowed).
2. Command blocks and copy-paste prompts must be functionally identical; translate only surrounding prose.
3. When a fact changes (counts, candidate hash, fields hidden by `hideNative`, passed tests, CI scope), update canonical status first and all four README summaries if they mention it. No language may claim "all native fields returned" while manifests hide fields.
4. Formatting is "deluxe": consistent banner/navigation/status callout/TOC/quick start/skill prompt/doc map; polished spacing, tables, short paragraphs, no stale duplicate details. Technical depth links out instead of bloating README.
5. Prompt in README is **only an entry point** to install and invoke the skill; it must not carry long technical instructions. Technical detail belongs in `skills/pev-event-creator/**`.

## 3. MCP documentation quality rules

- `instructions` must include: candidate status, `get_capabilities`/`get_reference` first, grilling/alignment before writing, revision discipline, preview/validate/compile/simulate_graph, default-deny `simulate_script` with reason (Node vm is not a security boundary), trusted-native-only `buildNative`, localization support (en/zh-CN/ja/ko), and the bundled skill path.
- Tool descriptions must be concise, honest, and actionable: no claims of sandboxing `simulate_script`; buildNative marked trusted-only; destructive tools annotated (default deny, destructiveHint true).
- Adding/changing a tool requires updating `SKILL.md`/`references/mcp-workflow.md` and tests (`studio/tests/mcp.test.ts`).
- Prompts (`design_event`, `audit_event`) must reflect current gates, language options, and default-deny simulation.

## 4. Agent skill governance

- Installed folder: `skills/pev-event-creator/` (also bundled in Studio ZIP at `PEV.Studio/skills/pev-event-creator/`).
- Frontmatter: `name: pev-event-creator`, description states grilling-first and supported intents.
- Must start with grilling questions before authoring; must have explicit recap/confirm phase; must not write/build without clarifying high-impact choices unless user says "just build".
- Must never enable/request unsafe simulation or native build for untrusted code; must report unverified runtime behavior honestly.
- Technical details live in `references/` (MCP workflow, core rules, script/native, localization, review checklist). Keep them aligned with `mcp.ts`, `spec.ts`, `KNOWN-ISSUES`.
- `scripts/install.py` copies the folder to an agent skills directory; `INSTALL.md` explains standard targets; README prompt tells an agent to install/use the skill without exposing technical detail.

## 5. Pre-checkpoint review checklist (docs lane)

1. `npm --prefix studio run docs` produces no diff; generated AI spec/llms match in-memory render; no malformed markdown tables.
2. `mcp.ts` instructions/descriptions and bundled `mcp.mjs` match; skill references name only existing tools/params; `design_event` supports all four languages.
3. Four READMEs: same status, versions, prompt, skill path, doc links; polished structure; no unqualified "completely player-owned", no unqualified "LTS/released", no stale counts (e.g. 182/110/3419/32953, Studio ZIP entry count, test counts).
4. KNOWN-ISSUES differences ledger: no false claims (e.g. tools reject `showIf:null` when they accept it); license/re-distribution risk of `host-enums` listed; privacy/evidence debts listed.
5. CHANGELOG/CONTRACT-CHANGELOG historical vs current entries clearly separated; superseded claims annotated.
6. Skill bundled in Studio ZIP and byte-identical; installer works; prompt copies cleanly; relative links valid.
7. Evidence README: candidate hashes/commit/labels match, unverified boundaries disclosed, privacy debts disclosed.

## 6. Audit lane requirement

Every 7-lane blank audit includes a dedicated **docs/MCP/localization** reviewer. It must check: README four-language parity and polish, prompt accuracy, skill installability/grilling behavior/reference freshness, MCP instructions/descriptions/resources, generated spec parity, status/counts/hash consistency, and localization terminology. A checkpoint cannot be called "uncontroversial" while a docs lane finding is open or while four-language wording contradicts runtime facts.
