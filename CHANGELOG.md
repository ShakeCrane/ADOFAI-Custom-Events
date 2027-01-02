# Changelog

Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Public developer language is governed by [docs/TRANSLATOR-CONTRACT.md](./docs/TRANSLATOR-CONTRACT.md); this page is the human-readable history.

## [Unreleased — 3.0.0 candidate]

`3.0.0` is **reserved** for the next release that passes the Contract gates. The 2026-12-31 `v3.0.0` Release was withdrawn on 2027-01-01.

`v3.0.0-rc.1` is a historical pre-release and is **not supported** for charts; its old event locks are not part of the current compatibility list.

### Added

- Translator Contract 1 (`docs/TRANSLATOR-CONTRACT.md`).
- Host public API baseline (now **762 entries** with a header SHA-256 check; initially 717 before the Host migration completed) and JS `pev.*` baseline (21 signatures / 9 callbacks).
- `legacyContentSha256V1` and `legacyAssemblySha256V1` manifest fields for old 2.0/2.1/withdrawn-3.0 package locks, documented in the AI manifest specification and changelogs.
- Runtime capability `scope.export-only`, advertised only by the read-only export `ExportScope` (not by normal runtime `CoreServices`, not declarable in manifests), so native modules can skip bundle/GPU initialization during export.
- `.pev3-migration.bak` backup before first v2→v3 save.
- LICENSE and third-party notices in Core, Studio and event distributions.
- Deterministic build settings and deterministic ZIP metadata.
- 6 native-family parameter tests (NF01–NF06), 8 NoiseField mask contract tests, V3-09 legacy lock test, 20 Python packaging/contract tests and 74 Studio tests (72 pass + 2 skipped without game assets).
- Complete local release entry `tools/build_release.py`: staged build of Core ZIP + Studio ZIP + 7 events + `SHA256SUMS.txt`, Studio root/templates/notices/host-enum checks, explicit `docs/third-party` allowlist, refusal of non-empty output, restricted transactional `--replace` (dist/release-* only), template rollback on failed `--sync-templates`.
- Default-deny MCP regression test for `simulate_script`; Core runtime parameter-type boundary test (NF06), 117 headless Core tests total, including Choice 4096/4097 budget preflight/isolation and direct ParamSpec Choice/fallback Enum normalization.
- r152 host enum catalog (`docs/host-enums.json`: 182 Managed DLLs scanned, 110 with enums, 3419 CLR enums, 32953 members) shared by Studio validate bundle and `pack_event.py` for strict Enum type/member/default checks.
- Installable `pev-event-creator` agent skill (grilling-first interview → MCP/CLI build → validation → localization → delivery), bundled in Studio ZIP; four-language deluxe READMEs with a copy-paste install/use prompt; MCP instructions/capabilities and `design_event` language support for zh-CN/en/ja/ko; documentation governance checklist and assets.

### Fixed

- Studio `simulate_script` disabled by default; no longer marked read-only.
- MCP server instructions, `design_event`/`audit_event` prompts, AI spec and llms.txt no longer instruct agents to call `simulate_script` by default; only a human may explicitly opt in for self-authored/audited scripts.
- Windows LF handling for generated AI docs.
- Build identity no longer embeds Git revision (`IncludeSourceRevisionInInformationalVersion=false`) and all packed text is LF, so clean rebuilds and post-commit rebuilds produce the same hashes; PEV.Core assembly/file version is now 3.0.0.0 instead of 0.0.0.0.
- NoiseField final mask clipping, per-mask alphaCutoff, per-target-tag alpha masks.
- Parameter injection for AddParticle / AddText / AddObject families.
- Native decoration passthrough now compares the manifest declaration with the real `PropertyInfo.type`; `String` color no longer writes into `AddParticle.color` (`MinMaxGradient`), incompatible declarations use a namespaced scope key, and explicit `Enum:<Name>` passthrough checks the host `enumType`.
- Runtime manifest parameter types are restricted to the documented table plus `Enum:`; `LongString` maps to the real `"Text"` PropertyInfo key, `File` always supplies `fileType` (default Audio), and `MinMaxGradient` cannot be declared to bypass coercion.
- Export-only scope skips bundle/GPU initialization in BlackHole, ColorGrading and NoiseField, removing the misleading shader/bundle warnings from `all-roundtrip` logs.
- Studio ZIP is atomic on write, single-root, notices complete; Studio build removes its `dist/build-*` staging directory on success and failure.
- Some documentation links/verification labels were corrected; known historical dead links remain listed in KNOWN-ISSUES.
- Candidate z–ac hardening: built-in `Ease`/`ParticleArcMode` alias targets loaded explicitly and never hijacked by a global same-named enum; host-resolvable raw enum names preserved while unresolvable forms are rewritten to AQN; non-enum defaults strictly shaped; Host no longer force-hides `maskingTarget`/`decorationImage` (measured `shown_when_Mask=True`); Rating defaults/bounds follow host Int32/Single contracts; `min/max` rejected for unrelated types; ignored `bin/obj/runtime/dist` and `studio/node_modules` are cleaned/reinstalled before builds and packed Jint/Acornima hashes rechecked.
- Candidate aa–ac parameter safety: `FloatPair` missing default rejected; `showIf`/`hideIf` reference existence and Int/Float/Bool comparison conversion validated; metadata fields parsed safely; `Choice` packages exceeding the process dropdown budget are isolated before publish without taking down the rest of the chart.
- Candidate ac tooling alignment (known limited cases, not full runtime equivalence): Studio `validate` and `pack_event` enforce matching type bounds, Rating range, Tile case, Choice options/default, Enum membership/default and FloatPair requirements; `pack_event` source collection was restricted to a package-shape allowlist; Studio `buildNative` exposes `PEV.Host.ADOFAI.dll` when installed/built.
- Candidate ad catalog/metadata/compatibility fixes: `docs/host-enums.json` regenerated from raw CLR metadata of the 182 r152 Managed DLLs (110 assemblies with enums, 3419 enums, 32953 members, per-input SHA-256) via committed `tools/HostEnumCatalog`; unqualified ambiguous enum simple names must be qualified; Core and tools reject malformed `unit/group/fileKind/hideNative/kind/packageId` metadata instead of throwing conversion exceptions; decoration native numeric conditions (`rotation`/`opacity`/`depth`/`failHitboxRotation`) validate comparison text; `pack_event` restores arbitrary resource directories/extensions/casing while excluding dev/secret/hidden/system entries; normative §2.3 added to `TRANSLATOR-CONTRACT`, four-language README and regenerated AI spec document real `hideNative`/UMM/TOFU/Choice limits.
- Candidate ae family/culture/packing fixes: undeclared decoration conditions now require the referenced native field to exist on the selected r152 `nativeType` family (AddText/AddParticle/AddObject subset tables) and Core requires exact nativeType case; JSON numeric condition values are formatted with InvariantCulture (decimal-comma locales no longer reject valid 0.5); public `EventRegistry.RegisterAll` preflights the per-package Choice budget before mutating registry state; Studio/pack require assembly qualification for duplicate full enum names (`System.ExceptionResource`/`System.ExceptionArgument`) and pack rejects non-string Choice object values; `pack_event` rejects hard links, case-insensitive build directories (`Bin`/`Obj`/`__PyCache__`), extended secret suffixes/names, and narrows `.log` matching to `.log`/`.log.<digits>` so `dialog.log.json` remains valid.
- Candidate af runtime/tooling fixes: PEV-owned `CheckIfShown` rules always evaluate with typed AND/Bool semantics (Color/LongString conditions and `Enabled` now work); `RegisterAll` keeps pending Choice reservations across calls; `pack_event` handles rotation-log/credential names and skips excluded hardlinks before rejecting collected hardlinks; HostEnumCatalog accepts an optional game-label argument; Studio `--tools-only` copies the host enum catalog.
- Candidate ag fixes: numeric `showIf`/`hideIf` compares Int/Rating/Float by value (InvariantCulture) so decimal-comma locales and `1.0`/`1e0`/`+5` spellings work; owned rule override preserves host invisible/group gates and restricts Bool semantics; Core rejects malformed `events`/`params`/`groups`/`options` containers; pack log/credential rules tightened without false positives on images or `.log.*.json`; skills are packaged from an explicit 9-file allowlist; README license corrected to AGPLv3 and rc.1 wording unified; skill references/HOST catalog wording corrected; MCP capabilities expose supported locales.
- Candidate ah stability fix: Windows script time budgets now use current-thread kernel+user CPU time (non-Windows falls back to monotonic wall-clock), so scheduler starvation no longer isolates legitimate scripts while CPU-heavy loops that stay under the statement limit still hit the CPU budget (tight empty loops are isolated first by the 200k statement limit); 12 concurrent Core runs passed 36/36 after previously failing 11/72 under load.
- Candidate ai sandbox/tolerance fixes: `Atomics` and `SharedArrayBuffer` are unavailable in the JS sandbox (removing the zero-CPU `Atomics.wait` hang); Windows thread-CPU budget is checked on every constraint callback and again after invocation returns via `CheckFinal`; Float `showIf`/`hideIf` tolerance now matches host `Mathf.Approximately`; skill install copies the project AGPLv3 `LICENSE`; pack credential prefixes and skill/HOST/README wording corrected.

### Security

- See `docs/KNOWN-ISSUES.md` for residual security limitations: opt-in `node:vm` simulation is still a full host escape, Trust is DLL-set-only TOFU, revocation is not an immediate kill switch, scripts/NoiseField/Video have no global resource budgets, and old public `lts-2.1.0` / `v3.0.0-rc.1` assets still carry the old default-on simulation path.

## [3.0.0] — 2026-12-31 — WITHDRAWN

This release and its tags were withdrawn on 2027-01-01. Do not use its assets as the current source of truth; see [docs/THIRD-PARTY-AUDIT-2027-01-01.md](./docs/THIRD-PARTY-AUDIT-2027-01-01.md) and [docs/KNOWN-ISSUES.md](./docs/KNOWN-ISSUES.md).
