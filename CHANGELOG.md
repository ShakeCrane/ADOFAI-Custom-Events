# Changelog

Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Public developer language is governed by [docs/TRANSLATOR-CONTRACT.md](./docs/TRANSLATOR-CONTRACT.md); this page is the human-readable history.

## [Unreleased — 3.0.0 candidate]

`3.0.0` is **reserved** for the next release that passes the Contract gates. The 2026-12-31 `v3.0.0` Release was withdrawn on 2027-01-01.

`v3.0.0-rc.1` is a historical pre-release and is **not supported** for charts; its old event locks are not part of the current compatibility list.

### Added

- Translator Contract 1 (`docs/TRANSLATOR-CONTRACT.md`).
- Host public API baseline (717 entries) and JS `pev.*` baseline (21 signatures / 9 callbacks).
- `legacyContentSha256V1` manifest field for old 2.0/2.1/withdrawn-3.0 package locks.
- `.pev3-migration.bak` backup before first v2→v3 save.
- LICENSE and third-party notices in Core, Studio and event distributions.
- Deterministic build settings and deterministic ZIP metadata.
- 5 native-family parameter tests, 8 NoiseField mask contract tests, V3-09 legacy lock test.

### Fixed

- Studio `simulate_script` disabled by default; no longer marked read-only.
- Windows LF handling for generated AI docs.
- NoiseField final mask clipping, per-mask alphaCutoff, per-target-tag alpha masks.
- Parameter injection for AddParticle / AddText / AddObject families.
- Documentation dead links and outdated verification/GO labels.

### Security

- See `docs/KNOWN-ISSUES.md` for residual security limitations (opt-in `node:vm` simulation is still not a real sandbox).

## [3.0.0] — 2026-12-31 — WITHDRAWN

This release and its tags were withdrawn on 2027-01-01. Do not use its assets as the current source of truth; see [docs/THIRD-PARTY-AUDIT-2027-01-01.md](./docs/THIRD-PARTY-AUDIT-2027-01-01.md) and [docs/KNOWN-ISSUES.md](./docs/KNOWN-ISSUES.md).
