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
> **Status: v3.0.0 LTS — released 2027-01-02.** The formal release ships `PEV.Core-3.0.0.zip` (Core + Host), `PEV.Studio-3.0.0.zip`, seven official `.event` packages and `SHA256SUMS.txt`; checksums, build reports and in-game evidence live in the [v3.0.0 LTS release evidence](./docs/evidence/2027-01-02-v3.0.0-release/README.md). All old GitHub Releases have been withdrawn: `lts-2.1.0` and the other old releases survive only as historical git tags with no executable Release, and the `v3.0.0-rc.1` Release and tag have been deleted. `v3.0.0` is the sole Latest. `v3.0.0-rc.1` is a historical pre-release and is **not supported**: charts saved with it that contain official event rows must remove and re-add those events or migrate them. The LTS promise covers Contract 1 events plus old 2.0/2.1 packages and charts; it does not cover rc.1. Maintenance follows the frozen specification: Contract/ABI, `pev.*`, manifest/storage, the official-event public surface and the MCP public surface are additive-only, while Core/Host internals are not frozen and may be adapted when a future ADOFAI/Unity update requires it. No fixed calendar SLA or EOL date is promised. See [SUPPORTED](./docs/SUPPORTED.md) and [Known Issues](./docs/KNOWN-ISSUES.md).

## Create an event with your Agent

Copy this prompt to any capable Agent. It installs the bundled **`pev-event-creator`** skill and lets the skill's grilling interview guide the whole workflow — all technical detail lives inside the skill.

```text
Install the `pev-event-creator` skill from this repository's `skills/pev-event-creator/` folder into your skills directory, then switch to that skill in grilling mode and help me create an ADOFAI custom event for PEV. Reply in English. Do not write code or build until you have interviewed me and I confirm the design.
```

The skill is also bundled in PEV Studio at `PEV.Studio/skills/pev-event-creator/` — see [Skill & install](./skills/README.md). Prefer clicking through a visual editor instead? Open [PEV Studio](./studio/README.md).

## Quick start

**Players**
1. Install Unity Mod Manager for *A Dance of Fire and Ice*.
2. From the v3.0.0 LTS Release, download `PEV.Core-3.0.0.zip` (and `PEV.Studio-3.0.0.zip` if you want the workshop) and verify every file against the Release's `SHA256SUMS.txt`. Install `PEV.Core-3.0.0.zip` through UMM's **Mods** tab — it contains both Core and Host. Do not use cached, mirrored or third-party copies of withdrawn 3.0.0 builds, `lts-2.1.0` or `rc.1`.
3. Put each chart's release `.event` files next to `level.adofai` (the seven official packages are included in the Release and checksummed). Script events run immediately; native events ask for one SHA-256 fingerprint approval covering `runtime/**/*.dll`.

**Builders** — .NET SDK (net48), Python 3.11+, Node.js 22.18+ with npm, ADOFAI r152 + UMM 0.33.0.0.

```powershell
python tools/restore_dependencies.py
cd studio; npm ci; cd ..
python tools/build_release.py --game-dir "<your ADOFAI install folder>"
python tools/test_v2_suite.py
```

The release entry builds Core ZIP, Studio ZIP, seven official `.event` packages and `SHA256SUMS.txt` into `dist/release-3.0.0/` from a clean tree. `docs/host-enums.json` is not committed or shipped: `build_release.py --game-dir` generates a temporary catalog outside the repository from your own local installation, and Studio validation/packing use an explicitly configured local catalog (`PEV_HOST_ENUMS_PATH`, or `--host-enums` for `pack_event.py` and the Studio build self-check). `PEV.Studio-3.0.0.zip` bundles the local generator source (`PEV.Studio/tools/HostEnumCatalog/`) with zero game data so standalone users can generate their catalog without cloning the repository. Without a catalog, `Enum:` validation fails closed while non-Enum checks still run. See [Host Enum Catalog](./docs/HOST-ENUM-CATALOG.md).

## How PEV fits together

<p align="center">
  <img src="./docs/assets/readme-flow.svg" alt="PEV architecture: PEV.Studio and chart-local .event packages feed PEV.Core; PEV.Host.ADOFAI adapts to the native game" width="100%"/>
</p>

- **Lean, feature-free core** — storage, UIDs, loading, trust isolation, lifecycle, and minimal arbitration. Every concrete effect lives in its own `.event`; nothing is hard-coded into `PEV.Core`.
- **Native first** — actions live on native tile events; decorations attach to native `AddDecoration` / `AddParticle` / `AddText` / `AddObject` rows so drag, transform, depth, duplication, undo/redo, and export come from the game itself. (The v3.0.0 in-game evidence covers all four native families — AddText/AddParticle/AddObject through synthetic native-family probe fixtures — including real rows, Inspector panels, undo/redo and save/reopen/export; the seven official packages still ship `AddDecoration`/action carriers. See KNOWN-ISSUES for the exact scope.)
- **Clean for players** — a single `pev3:` carrier token lives in native `tag` and is stripped from inputs, lists, names, and tags. Missing packages stay as lossless read-only records.
- **Stable developer language** — the [Translator Contract](./docs/TRANSLATOR-CONTRACT.md) is additive-only; game-specific adaptation sits in `PEV.Host.ADOFAI`, and Core/Host internals are not frozen.
- **Two tiers** — `script` (Jint JS, zero prompt) for most effects; `native` / `hybrid` C# when real GPU, audio, editor, or object capabilities are required.
- **Known boundary (disclosed)** — the PEV host no longer force-hides `decorationImage`/`maskingTarget` on ordinary carriers, but three official manifests deliberately use `hideNative` for native semantics their custom renderers do not implement: BlackHole hides `blendMode/maskingType/maskingTarget`; Video hides `maskingType/maskingTarget/syncFloorDepth`; NoiseField hides `blendMode`. These are explicit v3.0.0 LTS specification boundaries; do not claim all native fields are returned. See [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md).

## Security & resource boundaries

- **No script simulation** — `simulate_script` is not part of v3.0.0 LTS: the MCP server never executes package JavaScript, no Node `vm` script-simulation tool is exposed by the Studio/MCP tool surface, and the historical `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION` escape hatch enables nothing. `validate` is static; `simulate_graph` is numeric graph preview only. Runtime script behavior and real Jint timing require an in-game playtest.
- **Narrow trust** — TrustGate is first-use SHA-256 TOFU over the `runtime/**/*.dll` byte set only. It does not cover scripts, assets, manifest entry declarations, authors or the package as a whole. Revocation takes full effect on the next load/restart; assemblies already loaded at runtime cannot be unloaded. Native `.event` code runs in-process with the user's privileges once trusted.
- **Bounded resources** — scripts: 256 MiB aggregate memory (32 MiB per engine, at most 8 concurrently admitted engines) and 2000 ms aggregate CPU per rolling 5000 ms window. ColorGrading: 16 MiB per LUT file, LUT cache 8 entries / 12 MiB estimated, 8 active layers per module. Video: FFmpeg global concurrency 2, queue 16, 60 s wait; cache 64 entries / 256 MiB; at most 8,294,400 pixels per render texture, 8 RTs / 128 MiB estimated globally, 16 surfaces per session; only `ffmpeg` resolved from trusted absolute entries of the system PATH. NoiseField: 12 layers globally and 256 MiB estimated render-texture budget. Full limits, mechanics and remaining risks are in [SECURITY.md](./SECURITY.md) and [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md).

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

The seven packages are self-contained `.event` archives and together define eight events (`NoiseField.event` carries a decoration plus a state action). Keep existing chart packages pinned when upgrading. See [Studio showcase](./studio/SHOWCASE.md) for hybrid examples.

## Toolbox & docs

| Start here | Why |
|---|---|
| [Translator Contract](./docs/TRANSLATOR-CONTRACT.md) | The single governing promise for names, semantics, and additive change. |
| [AI & MCP Event Authoring Spec](./docs/AI-EVENT-SPEC.md) · [llms.txt](./llms.txt) | Complete manifest, `pev.*` script API, native `PEV.Contracts`, MCP workflow, cookbook. |
| [PEV Studio & MCP](./studio/README.md) | Visual event workshop, bundled templates, MCP server, native build. |
| [Agent Skill: pev-event-creator](./skills/pev-event-creator/SKILL.md) | Installable grilling-first workflow; technical references bundled inside. |
| [Documentation Governance](./docs/DOCUMENTATION-GOVERNANCE.md) | MCP/docs four-language synchronization and review checklist. |
| [Supported environment](./docs/SUPPORTED.md) | v3.0.0 LTS support matrix, maintenance promise and compatibility scope. |
| [Known Issues](./docs/KNOWN-ISSUES.md) | Current v3.0.0 LTS limitations, maintenance boundaries, residual risks and evidence limits. |
| [v3.0.0 LTS release evidence](./docs/evidence/2027-01-02-v3.0.0-release/README.md) | Release checksums, real-game compatibility/noise-probe reports, and limits. |
| [Event Development Guide](./docs/EVENT-DEVELOPMENT-GUIDE.md) · [Studio README](./studio/README.md) | Hands-on authoring and packaging details. |
| [Security](./SECURITY.md) · [Third-party notices](./docs/third-party/README.md) · [License](./LICENSE) | Trust model, limitations, attributions, AGPLv3 project license. |

### Build & test notes

- `build_release.py` stages every artifact, cleans ignored build outputs, reinstalls Studio dependencies from the lockfile, checks `docs/third-party` allowlisted notices, embedded templates/AI spec/skills, and rejects any bundled or embedded host-enum catalog; only clean source trees print `RELEASE DIR READY`. Dirty/`--allow-dirty` builds are marked as non-release candidates.
- `python tools/test_v2_suite.py` expects event runtime DLLs to exist; build first. Core tests run from the repository root (`tests/PEV.Core.Tests`), Studio tests with `npm test` (set `ADOFAI_GAME_DIR` for native build tests).
- Local release gates for v3.0.0 LTS: Core **131**, Python **23**, NoiseField mask **10**, Studio **75 pass / 2 skip** without game assets and **77 pass** with `ADOFAI_GAME_DIR`; Contracts v2 **497** / v3 **621**, Host **683** Contract-1 entries (34 `[Assembly-CSharp]` escape-hatch entries excluded per §2.1), JS **21 signatures + 9 callbacks**, MCP **15 tools / 2 prompts / 6 resources**, official events **7 packages / 8 events**, manifest **187 frozen vectors** (5 catalog-dependent Enum-member vectors skipped when no local enum catalog is configured), storage **76 golden vectors**, legacy fingerprint ledger **37 real assets**.
- GitHub Actions runs only Studio tests/MCP-surface checks and static/spec checks without a game install (script API, official events, manifest/storage contracts and their tool tests). It does not run Core 131, Python 23, mask 10, the release build or in-game tests; green CI is not in-game evidence. Read [Known Issues](./docs/KNOWN-ISSUES.md) for the known evidence limits.

<p align="center"><sub>PEV · Programmable Events for A Dance of Fire and Ice · Contract 1 · ABI v2 · v3.0.0 LTS (2027-01-02)</sub></p>
