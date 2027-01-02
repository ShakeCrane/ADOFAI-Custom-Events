# ADOFAI Custom Events (`PEV.Core 3.0.0`)

[PEV Studio](studio/README.md) · Optional in-game event authoring mod and MCP tools for agents.

<p align="center">
  <strong>English</strong> |
  <a href="./README.zh-CN.md">简体中文</a> |
  <a href="./README.ja.md">日本語</a> |
  <a href="./README.ko.md">한국어</a>
</p>

**Programmable Events Core (`PEV.Core`)** connects chart-local `.event` packages to the editor and runtime of *A Dance of Fire and Ice*. The core adds no effects on its own. Packages provide their presentation and behavior.

3.0.0 keeps the v2 event ABI. Independently installed UMM modules can register non-event chart objects using [`PEV.Contracts.Objects`](./src/PEV.Contracts/Objects/ObjectContracts.cs). See the [design history](./docs/LTS-DECISION.md) and the [2.1-era verification record](./docs/LTS-VERIFICATION.md) (Chinese; historical, not 3.0 acceptance).

**Status (2027-01-02):** the previous `v3.0.0` Release has been withdrawn; the `3.0.0` number is reserved for the next release that satisfies the [Translator Contract](./docs/TRANSLATOR-CONTRACT.md). The old [LTS-SPEC.md](./docs/LTS-SPEC.md) and [FINAL-LTS-VERDICT.md](./docs/FINAL-LTS-VERDICT.md) are historical implementation snapshots, not current promises. The independent audit is in [THIRD-PARTY-AUDIT-2027-01-01.md](./docs/THIRD-PARTY-AUDIT-2027-01-01.md). GitHub Latest is still the historical `lts-2.1.0`, whose Studio carries the old default-on `simulate_script`; it is not a supported or security-recommended build. `v3.0.0-rc.1` is a historical pre-release and is **not supported for charts**, including old charts saved with it: remove and re-add the affected events. See [KNOWN-ISSUES](./docs/KNOWN-ISSUES.md).

**Developer language:** the single governing promise is the [PEV Translator Contract](./docs/TRANSLATOR-CONTRACT.md) — stable names and semantics, additive-only changes, and game-version-bound adapters behind them.

---

## Core Philosophy

- **Zero concrete features in Core**: `PEV.Core` knows nothing about noise fields, video decoding, color grading, LUTs, curves, or black holes. Every feature lives 100% inside its own `.event` package.
- **Native-first parasitism**: Custom visual objects attach directly to native `AddDecoration` rows (inheriting dragging, scaling, rotation, depth, `MoveDecorations`, multi-selection, duplication, and `Ctrl+Z` / `Ctrl+Y`). Custom control actions attach cleanly to native tile events with vanilla-safe persistence.
- **Clean panels & player-owned native fields**: All four object families persist a single `pev3:<base64url>` token at the end of native `tag`; PEV strips it from the tag input, decoration list, `decorationTag`, `gameObject.name`, tag filters, and `IParamSnapshot.Tag`. The PEV host no longer forcibly hides `decorationImage` or `maskingTarget` (probe `shown_when_Mask=True`); **however some bundled official manifests still hide native fields via `hideNative`** (BlackHole: `blendMode/maskingType/maskingTarget`; Video: `maskingType/maskingTarget/syncFloorDepth`; NoiseField: `blendMode`) — this known conflict with unconditional field return is disclosed in [KNOWN-ISSUES.md](./docs/KNOWN-ISSUES.md) and requires implementation or an explicit maintainer waiver. Legacy `pev2:` + `pev/<id>` charts are read-only compatible and migrate automatically on save.
- **Chart-local packages**: Keep the required `.event` files next to each chart. Declare external assets explicitly for export. Missing packages leave read-only records.
- **Dual-tier `.event` architecture**:
  - **Light Tier (`JSON + JS`)**: Zero compilation, a few KB, runs silently in a hardened Jint sandbox with zero trust prompts.
- **Native Tier (embedded C# `.dll`)**: Only approve fingerprints from authors you trust. Approved modules execute inside the game process. Rejected modules stay inactive. **The current trust is a local SHA-256 fingerprint allowlist (TOFU), not a publisher signature, and it does not cover scripts/assets/entry declarations**; see [SECURITY.md](./SECURITY.md) and the independent audit.

---

## Seven Orthogonal Contact Surfaces (`PEV.Contracts`)

`PEV.Contracts.dll` defines seven event interfaces and a separate object registration protocol. It does not reference Harmony, Jint or `Assembly-CSharp`.

1. **Persistence & Identity** (`PEV.Contracts.Storage`) — `EditorComment(@PEV2)` actions plus the unified `pev3:` tag carrier for AddDecoration/AddParticle/AddText/AddObject, unique UIDs, legacy `pev2:` auto-migration, and immutable snapshot cloning.
2. **Packages, Virtual Assets & Trust Gate** (`PEV.Contracts.Packages`) — Chart-scoped `.event` discovery, virtual ZIP asset access, Mono assembly caching by `(packageId, sha256)`, SHA-256 trust confirmation, and fault isolation.
3. **Editor, Custom Widget Slot & Undo/Redo Transactions** (`PEV.Contracts.Editor`) — Panel pruning/injection, custom `IInspectorWidget` UI slots, and atomic `Ctrl+Z` / `Ctrl+Y` integration.
4. **Timeline & Deterministic Lifecycle** (`PEV.Contracts.Lifecycle`) — Compile, session start, tile trigger, frame/late updates, pause/resume, deterministic rewind, and disposal.
5. **Game World Bridge** (`PEV.Contracts.Game`) — Tiles, BPM/conductor clock, planets, play stats, decorations, input, live signals, and compile-time native event emission.
6. **Perceptual Output** (`PEV.Contracts.Output`) — Native decoration visual handles, generic camera render passes, `scrConductor`-synced audio/DSP + FFT spectrum, and overlay canvases.
7. **Execution & Multi-Event Arbitration** (`PEV.Contracts.Arbitration`) — Composable additive camera deltas, ordered fault-isolated camera post-process chain, scoped song ducking, priority control override stacks, and Light Tier JS sandbox (`pev.*`).

---

## Official `.event` Packages

The build outputs the Core ZIP, the Studio ZIP, seven packages and `SHA256SUMS.txt` in `dist/release-3.0.0/`. Keep existing chart packages pinned. For old packages with undeclared external files see the [attachment example](./examples/ChartAttachment.event).

| Package | Tier | Description |
|---|---|---|
| `CameraWarp.event` | Light (JS) | Native eased foreground flash paired with composable camera shake |
| `ScreenShake.event` | Light (JS) | Target-tile BPM-aware decaying camera shake |
| `Pulse.event` | Light (JS) | Smoothly fading pulsing overlay visual |
| `BlackHole.event` | Native (C#) | Depth-aware gravitational lens decoration (GPU compute + CPU fallback) |
| `ColorGrading.event` | Native (C#) | Full-screen grading with 4-way wheels, RGB/Hue curves, 8-band HSL, `.cube` LUTs, live scopes, and timeline crossfades |
| `Video.event` | Native (C#) | Decoration-backed video playback with Fit/Fill/Stretch, clip trim/loop/hold-last-frame, DSP sync, and automatic FFmpeg remux/transcode cache |
| `NoiseField.event` | Native (C#) | Multi-depth GPU noise field (`pev.noise-field` + companion `pev.noise-field-state`) with coastline, outline glow, custom colors, and planet contact ripples |

---

## Installation & Usage

1. Install [Unity Mod Manager (UMM)](https://www.nexusmods.com/site/mods/21) for *A Dance of Fire and Ice*.
2. Drag the `dist/release-3.0.0/PEV.Core-3.0.0.zip` produced by a fresh local build into UMM’s **Mods** tab. The official `v3.0.0` release is not published yet; do not use cached/withdrawn 3.0.0 archives. Published versions are under [GitHub Releases](https://github.com/ShakeCrane/ADOFAI-Custom-Events/releases).
3. Place the `.event` files your chart uses next to `level.adofai` in the chart folder, then open the chart in the editor.
4. Light Tier `.event` packages load immediately. The first time a Native Tier `.event` is encountered, confirm its event name and SHA-256 fingerprint once—thereafter it loads automatically.

---

## Repository Structure

```text
src/
├── PEV.Contracts/        # Event v2 + Object v1 (PEV.Contracts.dll)
├── PEV.Core/             # Pure feature-free micro-core (PEV.Core.dll)
├── PEV.EventSDK/         # Optional external open-source helpers for .event authors
├── Events/               # Source code for all 7 official self-contained .event packages
└── UnityShaders/         # HLSL / Compute / Unity shader sources
template-events/          # Ready-to-use packed v2.0 .event packages
tools/                    # Packaging, release build, purity test, and shader bundle tools
docs/                     # Architecture baseline, development guide, and third-party licenses
```

---

## Building & Testing

Prerequisites: .NET SDK (net48), Python 3.11+, Node.js 22.18+ with npm, and a local ADOFAI r152 installation with UMM 0.33.0.0 (tested version).

```powershell
# 1. Restore Jint / Acornima dependencies
python tools/restore_dependencies.py

# 2. Install the Studio build/test dependencies (once per checkout)
cd studio
npm ci
cd ..

# 3. Build Core + Studio + 7 .event packages + SHA256SUMS.txt into a fresh directory
python tools/build_release.py --game-dir "D:\Program Files (x86)\Steam\steamapps\common\A Dance of Fire and Ice"

# 4. Run purity lint (0 business terms in Core/Contracts) and package validation tests
python tools/test_v2_suite.py
```

`build_release.py` builds in a staging directory and verifies that the Studio ZIP embeds the freshly built packages. It refuses a non-empty `--out` directory instead of mixing old artifacts; pass `--out` a new path or `--replace` to rebuild from scratch. After changing an event package, run with `--sync-templates` and commit the updated `template-events/` before releasing from a clean checkout.

---

## Documentation & License

- [Core 2.0 Baseline & Verification Report (historical)](./docs/CORE-BASELINE.md) · [2.1-era verification record (historical, not 3.0 acceptance)](./docs/LTS-VERIFICATION.md)
- [`.event` 2.0 Development Guide](./docs/EVENT-DEVELOPMENT-GUIDE.md)
- [Complete AI & MCP Event Authoring Specification](./docs/AI-EVENT-SPEC.md) · [llms.txt](./llms.txt)
- [PEV Studio · Event Workshop & MCP](./studio/README.md)
- [Third-Party Licenses](./docs/third-party/README.md)
- Project License: [LICENSE](./LICENSE)
