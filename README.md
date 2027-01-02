<p align="center">
  <img src="./docs/assets/readme-banner.svg" alt="PEV — Programmable Events for A Dance of Fire and Ice" width="100%"/>
</p>

<p align="center">
  <strong>English</strong> ·
  <a href="./README.zh-CN.md">简体中文</a> ·
  <a href="./README.ja.md">日本語</a> ·
  <a href="./README.ko.md">한국어</a>
</p>

<p align="center">
  <em>Programmable Events Core — make ADOFAI events feel native, stay clean, and travel with the chart.</em>
</p>

> [!IMPORTANT]
> **Status: 3.0.0 candidate — not released, not LTS.** The old `v3.0.0` release was withdrawn, and `3.0.0` is reserved until the [Translator Contract](./docs/TRANSLATOR-CONTRACT.md) gates are met. GitHub Latest is still the historical `lts-2.1.0`, whose Studio carries the old default-on `simulate_script`; `v3.0.0-rc.1` is also a historical pre-release and is **not supported at all — charts saved with it must remove and re-add affected events**. See [Known Issues](./docs/KNOWN-ISSUES.md) and the [current in-game evidence](./docs/evidence/2027-01-02-current/README.md).

## Create an event with your Agent

Copy this prompt to any capable Agent. It installs the bundled **`pev-event-creator`** skill and lets the skill's grilling interview guide the whole workflow — all technical detail lives inside the skill.

```text
Install the `pev-event-creator` skill from this repository's `skills/pev-event-creator/` folder into your skills directory, then switch to that skill in grilling mode and help me create an ADOFAI custom event for PEV. Reply in English. Do not write code or build until you have interviewed me and I confirm the design.
```

The skill is also bundled in PEV Studio at `PEV.Studio/skills/pev-event-creator/` — see [Skill & install](./skills/README.md). Prefer clicking through a visual editor instead? Open [PEV Studio](./studio/README.md).

## Quick start

**Players**
1. Install Unity Mod Manager for *A Dance of Fire and Ice*.
2. Install a locally built `PEV.Core-3.0.0.zip` through UMM's **Mods** tab. Do not use cached/withdrawn 3.0.0 archives or the old public Latest/rc.1 builds.
3. Put each chart's `.event` files next to `level.adofai`. Script events run immediately; native events ask for one SHA-256 fingerprint approval.

**Builders** — .NET SDK (net48), Python 3.11+, Node.js 22.18+ with npm, ADOFAI r152 + UMM 0.33.0.0.

```powershell
python tools/restore_dependencies.py
cd studio; npm ci; cd ..
python tools/build_release.py --game-dir "<your ADOFAI install folder>"
python tools/test_v2_suite.py
```

The release entry builds Core ZIP, Studio ZIP, seven official `.event` packages, and `SHA256SUMS.txt` into `dist/release-3.0.0/` from a clean tree. See [Toolbox & docs](#toolbox--docs) for details.

## How PEV fits together

<p align="center">
  <img src="./docs/assets/readme-flow.svg" alt="PEV architecture: PEV.Studio and chart-local .event packages feed PEV.Core; PEV.Host.ADOFAI adapts to the native game" width="100%"/>
</p>

- **Lean, feature-free core** — storage, UIDs, loading, trust isolation, lifecycle, and minimal arbitration. Every concrete effect lives in its own `.event`; nothing is hard-coded into `PEV.Core`.
- **Native first** — actions live on native tile events; decorations attach to native `AddDecoration` / `AddParticle` / `AddText` / `AddObject` rows so drag, transform, depth, duplication, undo/redo, and export come from the game itself. (Current in-game evidence covers `AddDecoration` rows; the other three families' metadata injection is tested separately — see KNOWN-ISSUES.)
- **Clean for players** — a single `pev3:` carrier token lives in native `tag` and is stripped from inputs, lists, names, and tags. Missing packages stay as lossless read-only records.
- **Stable developer language** — the [Translator Contract](./docs/TRANSLATOR-CONTRACT.md) is additive-only; game-specific adaptation sits in `PEV.Host.ADOFAI`.
- **Two tiers** — `script` (Jint JS, zero prompt) for most effects; `native` / `hybrid` C# when real GPU, audio, editor, or object capabilities are required.
- **Known promise conflict (disclosed)** — the PEV host no longer force-hides `decorationImage`/`maskingTarget`, but some official manifests still use `hideNative` to hide native fields (BlackHole: `blendMode/maskingType/maskingTarget`; Video: `maskingType/maskingTarget/syncFloorDepth`; NoiseField: `blendMode`). This needs implementation or an explicit maintainer waiver; see [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md).

## Official event packages

| Package | Tier | What it shows |
|---|---|---|
| `CameraWarp.event` | Light · JS | Native eased camera motion and flash |
| `ScreenShake.event` | Light · JS | BPM-aware, target-tile camera shake |
| `Pulse.event` | Light · JS | Smoothed overlay pulse with bounded lifecycle |
| `BlackHole.event` | Native · C# | Depth-aware gravitational lens decoration |
| `ColorGrading.event` | Native · C# | Full-screen grading with curves, LUTs, scopes, editor widget |
| `Video.event` | Native · C# | Decoration-backed video plane with export/FFmpeg cache |
| `NoiseField.event` | Native · C# | Multi-depth GPU noise field + companion state action |

All seven are self-contained `.event` archives; keep existing chart packages pinned when upgrading. See [Studio showcase](./studio/SHOWCASE.md) for hybrid examples.

## Toolbox & docs

| Start here | Why |
|---|---|
| [Translator Contract](./docs/TRANSLATOR-CONTRACT.md) | The single governing promise for names, semantics, and additive change. |
| [AI & MCP Event Authoring Spec](./docs/AI-EVENT-SPEC.md) · [llms.txt](./llms.txt) | Complete manifest, `pev.*` script API, native `PEV.Contracts`, MCP workflow, cookbook. |
| [PEV Studio & MCP](./studio/README.md) | Visual event workshop, bundled templates, MCP server, native build. |
| [Agent Skill: pev-event-creator](./skills/pev-event-creator/SKILL.md) | Installable grilling-first workflow; technical references bundled inside. |
| [Documentation Governance](./docs/DOCUMENTATION-GOVERNANCE.md) | MCP/docs four-language synchronization and review checklist. |
| [Known Issues](./docs/KNOWN-ISSUES.md) | Honest status, residual blockers, and candidate gates. |
| [Current evidence](./docs/evidence/2027-01-02-current/README.md) | Candidate hashes, real-game compatibility/noise-probe reports, and limits. |
| [Event Development Guide](./docs/EVENT-DEVELOPMENT-GUIDE.md) · [Studio README](./studio/README.md) | Hands-on authoring and packaging details. |
| [Security](./SECURITY.md) · [Third-party notices](./docs/third-party/README.md) · [License](./LICENSE) | Trust model, limitations, attributions, AGPLv3 project license. |

### Build & test notes

- `build_release.py` stages every artifact, cleans ignored build outputs, reinstalls Studio dependencies from the lockfile, checks `docs/third-party` allowlisted notices, embedded templates/AI spec/host-enum catalog, and only prints `RELEASE DIR READY` for clean source trees. Dirty/`--allow-dirty` builds are marked as non-release candidates.
- `python tools/test_v2_suite.py` expects event runtime DLLs to exist; build first. Core tests run from the repository root (`tests/PEV.Core.Tests`), Studio tests with `npm test` (set `ADOFAI_GAME_DIR` for native build tests).
- This repository is a candidate in active audit. Read [Known Issues](./docs/KNOWN-ISSUES.md) before treating any green test as a release claim.

<p align="center"><sub>PEV · Programmable Events for A Dance of Fire and Ice · Contract 1 · ABI v2 · 3.0.0 candidate</sub></p>
