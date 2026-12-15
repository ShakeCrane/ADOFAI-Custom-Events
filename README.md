# ADOFAI Programmable Events

A Unity Mod Manager mod for *A Dance of Fire and Ice* that lets chart authors place
custom events in the official editor, and lets anyone ship those events as independent
`.event` packages with their own scripts, icons and parameters.

**A custom-event chart still opens in the vanilla game.** Core stores event data in
vanilla editor comments or native decoration rows.

---

## What it does

- **In the editor** — custom events appear in the palette next to vanilla events, with a
  category, name and icon. You place, copy, multi-select, duplicate, delete and edit them
  the same way, using the game's own property controls.
- **In game** — each placed event runs its package's JavaScript, driven by the song clock.
  Each instance has its own isolated script state.
- **Without the mod** — the level opens in the vanilla game. With Core enabled, a missing
  package leaves its event data in the chart so that reinstalling the package can restore it.

---

## Install

1. Install [Unity Mod Manager](https://www.nexusmods.com/site/mods/21) if you have not.
2. Download `PEV.Core-<version>.zip` from the [latest GitHub Release](https://github.com/ShakeCrane/ADOFAI-Custom-Events/releases/latest).
3. In UMM, use **Mods → Install Mod** and pick the zip.
4. To use the noise field, place [`NoiseField.event`](https://github.com/ShakeCrane/ADOFAI-Custom-Events/raw/refs/heads/main/template-events/NoiseField.event) next to the `.adofai` chart, then open the chart.
5. Place `BlackHole.event` for black-hole decorations, `Video.event` for video decorations, or `ColorGrading.event` for full-screen grading. See the [player install and event guide](docs/INSTALL-zh-CN.md).

Video needs no extra software for MP4/MOV/M4V (H.264, HEVC, AV1), AVI, WMV and VP8 WebM.
The compatibility layer handles other tested combinations such as MKV, FLV, TS, Theora, ProRes and VP9 WebM. Install FFmpeg beside the mod or on `PATH` for automatic conversion to `Mods/PEV.Core/video-cache/`. Use a chart-relative path for video files. [Video validation](docs/VIDEO-VALIDATION.md).

The Core package contains no events. Each chart loads `.event` files from its own
directory only. Missing declared packages produce a notification and preserve event data;
the game's chart export includes declared packages and same-directory media referenced by event `File` parameters.

---

## Write an event

Start with the **[.event core principles & development standard](docs/EVENT-DEVELOPMENT-GUIDE.md)**, then use the
**[EVENT-SDK](docs/EVENT-SDK.md)** for the technical manifest, runtime API and examples.
Run these commands from the repository root to build the `Pulse` example:

```bash
python tools/pack_event.py --check src/Events/Pulse.event
python tools/pack_event.py src/Events/Pulse.event -o Pulse.event
```

Place the resulting `Pulse.event` next to a saved `.adofai` chart and reopen it with Core enabled.

---

## Example events

Download the packages you need from [`template-events/`](template-events/) and place them beside the chart. `NoiseField.event` contains both the noise field and its state control. CameraWarp and ScreenShake require Core API 3.

| Event | Demonstrates |
|---|---|
| `CameraWarp` | A foreground flash with selectable easing and a simultaneous camera shake. [Download](https://github.com/ShakeCrane/ADOFAI-Custom-Events/raw/refs/heads/main/template-events/CameraWarp.event) |
| `ScreenShake` | A shake timed to the target tile and its local tempo. The target can precede the event. [Download](https://github.com/ShakeCrane/ADOFAI-Custom-Events/raw/refs/heads/main/template-events/ScreenShake.event) |
| `Pulse` | A drifting, rotating square with smooth fades and song-synced breathing. [Download](https://github.com/ShakeCrane/ADOFAI-Custom-Events/raw/refs/heads/main/template-events/Pulse.event) |
| `ColorGrading` | Full-screen colour grading with curves, colour wheels, LUTs and a floating editor panel. [Download](https://github.com/ShakeCrane/ADOFAI-Custom-Events/raw/refs/heads/main/template-events/ColorGrading.event) |
| `NoiseField` | Stored as a real decoration: place, drag, resize, duplicate and retag it with the editor's own tools; MoveDecorations drives it by tag. [Download](https://github.com/ShakeCrane/ADOFAI-Custom-Events/raw/refs/heads/main/template-events/NoiseField.event) |
| `BlackHole` | A decoration-backed gravitational lens that distorts only content drawn beneath its native depth. [Download](https://github.com/ShakeCrane/ADOFAI-Custom-Events/raw/refs/heads/main/template-events/BlackHole.event) |
| `NoiseFieldState` | Controls matching noise fields by tag, including warning and activation |
| `Video` | Plays a video file on a real decoration, locked to the song clock. Drag, resize, rotate, depth and tag it like any decoration. Widely supported formats play directly; the rest are converted once to a cache. [Download](https://github.com/ShakeCrane/ADOFAI-Custom-Events/raw/refs/heads/main/template-events/Video.event) |

---

## Build from source

Requires Python 3, the .NET SDK with .NET Framework 4.8 build support, and your own ADOFAI
installation with Unity Mod Manager. Set `ADOFAI_GAME_DIR` to the game directory and restore
the pinned script dependencies before building. For example, in PowerShell:

```powershell
$env:ADOFAI_GAME_DIR = 'X:\SteamLibrary\steamapps\common\A Dance of Fire and Ice'
python tools/restore_dependencies.py
python tools/build_release.py --version 1.0.0
```

That builds `src/PEV.Core` and writes the core-only `dist/PEV.Core-<version>.zip`
alongside `NoiseField.event` (field plus state control), `Video.event`, `ColorGrading.event` and `BlackHole.event`. Build the smaller examples individually with `tools/pack_event.py`.
See the [Core 1.0.0 baseline & deep audit](docs/CORE-BASELINE.md) for the frozen architecture, theoretical limits and verification record.

The build uses assemblies from your local game installation. The checked-in shader bundles
are sufficient for packaging. To edit or rebuild shaders, start with the [shader source notes](src/UnityShaders/Reference/README.md).
The colour grading and black-hole bundles have their own reproducible builds:

```bash
python tools/build_color_grading_bundle.py --unity <Unity 6000.3.25f1 Editor.exe> \
    --project <new scratch directory> --output src/Events/ColorGrading.event/assets
python tools/build_blackhole_shader_bundle.py --unity <Unity 6000.3.25f1 Editor.exe> \
    --project <new scratch directory> --output src/Events/BlackHole.event/assets
```

---

## How it works

```
Editor palette click
  → AddEvent / AddDecoration hook attaches unique instance data
  → author edits values in the native property panel (clean, internal carrier fields hidden)
  → copy / paste / duplicate / undo / redo preserve strict 1:1 instance identities
  → the chart saves its package dependencies in pevEvents
  → event data travels in @PEV1 comments or AddDecoration with a pev1: payload
  → Core finds the chart's .event files and restores the instances on load
  → runtime drives each instance's isolated script from the song clock
```

See the [event development standard](docs/EVENT-DEVELOPMENT-GUIDE.md) for permanent design principles and the
[Core 1.0.0 baseline & audit report](docs/CORE-BASELINE.md) for architecture, limits and full test results.

---

## Status

**`PEV.Core 1.0.0` (frozen baseline `core-baseline-v1.0.0-r150`)** — audited across all 93 non-diagnostic Core source files and verified on game build `r150`, Unity `6000.3.25f1`, Mono backend, UMM `0.32.5.0`:

- custom events and native-backed decorations save, reload and survive vanilla open/save without data loss
- single/multi-selection, batch duplication, copy/paste, undo/redo and delete maintain strict 1:1 unique instance identities with clean panels and empty default tags
- script sandbox enforces bounded memory, statements, recursion, array size, regex timeout and JSON depth with zero CLR exposure
- continuous effects, GPU/CPU field pipelines, full-screen color grading and clock-locked video surfaces pass **313/313** real-game tests and **47/47** packaging/script tests with zero failures

Multi-GPU vendor diversity, extreme concurrency stress tests and future ADOFAI builds beyond `r150` remain outside the local test environment. See [CORE-BASELINE.md](docs/CORE-BASELINE.md) for details.

---

## Licence

The project is distributed under [AGPL-3.0](LICENSE). The independent noise-field
package includes assets and shader work derived from Phira-Pro; see the notices in
the package and the [reference record](docs/NOISEFIELD-REFERENCE.md).
