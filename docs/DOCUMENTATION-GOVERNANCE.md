# Documentation, MCP & Localization Governance

This document is the review checklist for PEV's public surface: READMEs, generated specifications, MCP instructions/tool descriptions, the installable agent skill, and localized status/evidence text. It is enforced by the docs audit lane in every audit round and by maintainers before any release checkpoint.

## 1. Single sources of truth

| Surface | Canonical source | Generated/derived artifacts | Sync rule |
|---|---|---|---|
| Event/manifest/script/native spec | `studio/shared/spec.ts` | `docs/AI-EVENT-SPEC.md`, `llms.txt`, MCP `get_reference`/resources, prompts | Run `npm --prefix studio run docs` after every `spec.ts` change; generated files must match byte-for-byte (LF). |
| MCP protocol | `studio/server/mcp.ts` | bundled `studio/server/mcp.mjs` in Studio ZIP | Instructions and tool descriptions must match the current workflow/skill and never promise removed/unsafe behavior. Tests must cover capability fields, the exact 15-tool surface, the absence of script simulation and that the legacy opt-in environment variable enables nothing. |
| Agent workflow | `skills/pev-event-creator/SKILL.md` + `references/` | bundled `PEV.Studio/skills/pev-event-creator/**` | Skill is grilling-first; technical details live in references; keep tool names/schemas/defaults aligned with `mcp.ts`/`spec.ts`. Never instruct an agent to call or request a removed script-simulation tool. |
| Entry documentation | Four README files | none | Changes to status, release asset, quick start, prompt, skill, install, supported versions, security/resource boundaries or claims update **all four** in the same change. |
| Contract/status | `docs/TRANSLATOR-CONTRACT.md`, `docs/SUPPORTED.md`, `docs/SECURITY.md`, `docs/KNOWN-ISSUES.md`, `docs/CONTRACT-CHANGELOG.md`, `CHANGELOG.md`, evidence README | none | Facts/counts/hashes must match actual tree; historical entries are append-only and marked historical when superseded. `CONTRACT-CHANGELOG` is append-only. |
| Host enum catalog | `tools/HostEnumCatalog/Program.cs` + the user's local game Managed DLLs | user-local catalog outside the repository, consumed explicitly via `PEV_HOST_ENUMS_PATH` / `--host-enums` | Never commit or ship a catalog; Core/Studio ZIPs, bundles and event packages must contain no `host-enums.json`, embedded payload or shipped reference. Public CI uses a synthetic fixture. Historical public copies and their unconfirmed licensing are disclosed in `KNOWN-ISSUES`. |
| Release evidence | final release build output, checksums and in-game reports | `docs/evidence/2027-01-02-v3.0.0-release/README.md` and its assets | Final evidence is produced by the release owner from the release commit; do not invent hashes or copy candidate hashes as release hashes. Historical candidate evidence snapshots stay unchanged. |

## 2. Four-language synchronization matrix

Supported public locales: **English (`en`), Simplified Chinese (`zh-CN`), Japanese (`ja`), Korean (`ko`)**.

| Artifact | en | zh-CN | ja | ko | Required when |
|---|---|---|---|---|---|
| `README.md` | `README.md` | `README.zh-CN.md` | `README.ja.md` | `README.ko.md` | Any public-facing change: status, release assets, prompt, skill install, quick start, feature/limitation claims, tested versions, security/resource boundaries, links. |
| Event/parameter display text | manifest maps | manifest maps | manifest maps | manifest maps | Any authored event/example; at least English + user language, all four when project claims four-language readiness. |
| Skill conversation/output | English | 中文 | 日本語 | 한국어 | Agent replies in user's language; manifest labels in requested locales; terminology follows `references/localization.md`. |
| `KNOWN-ISSUES`/`CHANGELOG`/evidence | English/Chinese mixed (current working language) | — | — | — | Existing practice: update accurate facts in the canonical file; READMEs summarize status in four languages and link to canonical docs. Do not let four READMEs drift from canonical status. |

Rules:

1. Four READMEs must express the same factual claims, same status block (**v3.0.0 LTS released 2027-01-02**, release assets, old Releases withdrawn, rc.1 unsupported, maintenance promise), same tested versions (r152 / Unity 6000.3.25f1 / UMM 0.33.0.0), same security/resource boundaries, same prompt behavior, same relative links (localized labels allowed). Any other language claiming "latest candidate", "rc.1 supported", "simulator available" or "host-enums shipped" is a defect.
2. Command blocks and copy-paste prompts must be functionally identical; translate only surrounding prose. Install instructions must use the formal v3.0.0 LTS Release assets and their `SHA256SUMS.txt`.
3. When a fact changes (counts, release hashes, fields hidden by `hideNative`, passed tests, CI scope, resource caps), update canonical status first and all four README summaries if they mention it. No language may claim "all native fields returned" while manifests hide fields, or claim Studio/MCP executes package JS.
4. Formatting is "deluxe": consistent banner/navigation/status callout/quick start/skill prompt/doc map/security block; polished spacing, tables, short paragraphs, no stale duplicate details. Technical depth links out instead of bloating README.
5. Prompt in README is **only an entry point** to install and invoke the skill; it must not carry long technical instructions. Technical detail belongs in `skills/pev-event-creator/**`.
6. Historical evidence directories (for example `docs/evidence/2027-01-02-current/`) are snapshots and must not be rewritten to the new status.

## 3. MCP documentation quality rules

- `instructions` must include: v3.0.0 LTS status, `get_capabilities`/`get_reference` first, grilling/alignment before writing, revision discipline, preview/validate/compile/simulate_graph, the fact that the server never executes package JavaScript (no script-simulation tool, no opt-in switch or environment variable — do not even name the removed tool or legacy variable in instructions/prompts), trusted-native-only `buildNative`, local `Enum:` catalog via explicit `PEV_HOST_ENUMS_PATH`, localization support (en/zh-CN/ja/ko), and the bundled skill path.
- Tool descriptions must be concise, honest, and actionable: describe the actual 15-tool surface; no script-execution tool exists; `buildNative` marked trusted-only; destructive tools annotated where applicable.
- Adding/changing a tool requires updating `SKILL.md`/`references/mcp-workflow.md` and tests (`studio/tests/mcp.test.ts`); the MCP public surface baseline (`tools/abi/PEV.Mcp-3.0.0.json`, 15 tools / 2 prompts / 6 resources) is additive-only.
- Prompts (`design_event`, `audit_event`) must reflect current LTS rules, language options, static validation, unverified runtime behavior and no script-simulation capability (and must never mention the removed tool or its old environment variable).
- Mapping for code/ABI/status numbers: Contracts v2 **497** / v3 **621**, Host **683** (+34 `[Assembly-CSharp]` escape-hatch entries excluded per §2.1), JS **21 signatures + 9 callbacks**, MCP **15 tools / 2 prompts / 6 resources**, official events **7 packages / 8 events**, manifest **187 frozen vectors**, storage **76 golden vectors**, legacy fingerprint ledger **37 real assets**.

## 4. Agent skill governance

- Installed folder: `skills/pev-event-creator/` (also bundled in Studio ZIP at `PEV.Studio/skills/pev-event-creator/`).
- Frontmatter: `name: pev-event-creator`, description states grilling-first and supported intents.
- Must start with grilling questions before authoring; must have explicit recap/confirm phase; must not write/build without clarifying high-impact choices unless user says "just build".
- Must never attempt or request script simulation: LTS Studio/MCP has no `simulate_script`, no Node `vm` tool and no opt-in escape hatch. It must report unverified runtime behavior honestly and rely on static `validate`, graph `simulate_graph`, code review and in-game playtesting.
- Must never enable `buildNative` for untrusted code; must explain that trust is local SHA-256 TOFU over `runtime/**/*.dll` only, does not cover scripts/assets/authors, and revocation takes effect on next load/restart.
- Must explain local host-enum generation: generate the catalog with `tools/HostEnumCatalog` from the user's own legal game install outside the repository and pass it explicitly via `PEV_HOST_ENUMS_PATH`/`--host-enums`; without it `Enum:` validation fails closed; never fabricate or commit a catalog.
- Technical details live in `references/` (MCP workflow, core rules, script/native, localization, review checklist). Keep them aligned with `mcp.ts`, `spec.ts`, `KNOWN-ISSUES` and the disclosed official `hideNative` boundaries.
- `scripts/install.py` copies the folder to an agent skills directory; `INSTALL.md` explains standard targets; README prompt tells an agent to install/use the skill without exposing technical detail.

## 5. Pre-release review checklist (docs lane)

1. `npm --prefix studio run docs` produces no diff; generated AI spec/llms match in-memory render; no malformed markdown tables.
2. `mcp.ts` instructions/descriptions and bundled `mcp.mjs` match; skill references name only existing tools/params; `design_event` supports all four languages; no `simulate_script`, Node `vm` tool, opt-in switch or old env var is promised anywhere; no `host-enums.json` is referenced as shipped.
3. Four READMEs: same v3.0.0 LTS status, release assets, versions, prompt, skill path, doc links, security/resource boundaries; polished structure; no unqualified "completely player-owned", no stale candidate/rc.1/host-enums/simulator wording, no stale counts (Core 131, Python 23, mask 10, Studio 75+2/77, ABI 497/621, Host 683+34, JS 21+9, MCP 15/2/6, official 7/8, manifest 187, storage 76, legacy 37).
4. KNOWN-ISSUES differences ledger: no false claims (e.g. tools reject `showIf:null` when they accept it); trust/resource/hideNative boundaries listed; local-only host-enums and historical public-copy risk listed; privacy/evidence debts listed.
5. CHANGELOG/CONTRACT-CHANGELOG historical vs current entries clearly separated; superseded claims annotated; withdrawn entries remain; CONTRACT-CHANGELOG only appended.
6. Skill bundled in Studio ZIP and byte-identical; installer works; prompt copies cleanly; relative links valid.
7. Evidence README: final v3.0.0 LTS hashes/commit/labels match the release build, unverified boundaries disclosed, privacy debts disclosed; historical evidence snapshots unchanged.

## 6. Audit lane requirement

Every blank audit includes a dedicated **docs/MCP/localization** reviewer. It must check: README four-language parity and polish, prompt accuracy, skill installability/grilling behavior/reference freshness, MCP instructions/descriptions/resources, generated spec parity, status/counts/hash consistency, absence of script-simulation promises, local-only host-enums wording, and localization terminology. A release checkpoint cannot be called "uncontroversial" or release-ready while a docs lane finding is open or while four-language wording contradicts runtime facts.
