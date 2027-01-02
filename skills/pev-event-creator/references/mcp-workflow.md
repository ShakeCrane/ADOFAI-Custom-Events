# MCP and CLI Workflow Reference

## Connecting

PEV Studio's MCP server is bundled at `PEV.Studio/studio/server/mcp.mjs` (stdio transport, v3.0.0 LTS). A client connects by launching that file with Node.js >= 22.18. The public surface is **15 tools, 2 prompts and 6 resources**. It never executes package JavaScript: there is no script-simulation tool, no Node `vm` script-simulation capability, and no environment variable or opt-in switch that enables one (the historical `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION` variable has no effect).

The server instructions tell an agent to follow this skill's grilling protocol, call `get_capabilities` first, and state that the server never executes package JavaScript and that runtime behavior must be verified by static validation or an in-game playtest. The skill is bundled at `PEV.Studio/skills/pev-event-creator/SKILL.md`.

For `Enum:` parameters, the server's `validate` uses a **local host enum catalog** only when `PEV_HOST_ENUMS_PATH` is set in the MCP server process environment. No catalog is bundled, committed or auto-discovered. Ask the user for the path of the catalog they generated locally from their own legal game installation (with `tools/HostEnumCatalog`, outside the repository); without one, `Enum:` checks fail closed as unverifiable while non-Enum validation still works.

## Tool contract (names and arguments)

All project names are short stable strings. `revision` is the opaque string returned by the latest `open_project`/write/build response. Every write/build call must use the latest revision.

### Discovery (read-only)

- `get_capabilities {}` → core/Studio versions, templates (`pulse|shake|spectrum|blank|showcase`), examples (7 official `.event` names), node catalog, capabilities, callbacks, control keys, native actions, categories, param type notes, sandbox limits, intent matrix, reference topics, `skill` path, authoring protocol, locales.
- `get_reference {topic}` where topic is one of `overview`, `manifest`, `script-api`, `native-contracts`, `studio-workflow`, `cookbook` → authoritative generated markdown + structured data. MCP resources `pev://spec/<topic>` carry the same docs.

### Project lifecycle

- `list_projects {}` → `{projects:[...]}`.
- `open_project {name}` → `{name, revision, project, diagnostics, author, undo, redo}`; `manifest`, `sources`, `assets`, `graphs` live under `project`.
- `create_project {name, packageId, template}` → creates a project from a bundled template.
- `import_package {name, base64 | example}` → exactly one of `base64` (a `.event` ZIP) or `example` (bundled official name such as `Pulse.event`, `NoiseField.event`).
- `apply_changes {name, revision, changes:[...], dryRun?}` → one undoable transaction. `dryRun:true` returns diagnostics + JSON-pointer diff without saving. Change ops include manifest/metadata/settings/parameter/event/source/asset/graph edits; use `op:"source"` to write source text and `graph:null` to detach graph-generated code. Always preview a non-trivial change first.
- `undo {name, revision}` / `redo {name, revision}` → history navigation.
- `read_source {name, path}` → text source by package-relative path.
- `add_asset {name, revision, path, base64}` → add binary at a new package-relative path.
- `validate {name}` → `{revision, valid, diagnostics}` without building. Checks manifest rules and statically lints `pev.*` API usage; it never runs scripts. `Enum:` checks need an explicitly configured local catalog (above).
- `compile_graph {name, id}` → generated JS for a graph event without detaching it.
- `simulate_graph {name, id, seconds?, bpm?, params?, spectrum?}` → deterministic numeric graph preview (camera/overlays), read-only. It does not load a chart and does not execute scripts.
- `build {name, revision, buildNative?}` → `{output path, size, hashes}`. Default `buildNative:false`. Set true only for trusted native C# sources when `ADOFAI_GAME_DIR` and the net48 toolchain are configured. Native trust is local SHA-256 TOFU over `runtime/**/*.dll` only and does not cover scripts/assets/authors.

**Removed tool:** `simulate_script` **does not exist** in the v3.0.0 LTS tool surface. Do not call it, ask the user to enable it, or attempt any workaround for running package JavaScript outside the game. There is no Node `vm` script-simulation tool and no environment variable/opt-in. Rely on static `validate`, `simulate_graph`, `compile_graph`, manual code review, and report runtime behavior as unverified until the user playtests in game.

### Prompts

- `design_event {idea, preferNoPrompt?: yes|no|auto, language?: zh-CN|en|ja|ko}` — intent-aligned event design prompt.
- `audit_event {projectName}` — systematic audit prompt over manifest, lifecycle, resources, native fidelity. Both prompts state that the server never executes package JavaScript and that runtime checks are unverified by Studio.

## Recommended call sequence

1. `get_capabilities` → `get_reference` (overview, manifest, and script-api or native-contracts + cookbook).
2. `list_projects`/`open_project` if editing; otherwise `create_project` or `import_package` or use existing PEV Studio project created by the user.
3. Compose manifest + sources (see `core-rules.md`). Use `apply_changes({dryRun:true})`, review diagnostics/diff, then commit the same changes on the current revision.
4. `validate` → fix until `valid:true` (zero errors). Re-read diagnostics; warnings need judgment. Without a local catalog, `Enum:` diagnostics fail closed — ask for the user's local catalog path instead of fabricating data.
5. `compile_graph`/`simulate_graph` for graph-authored events. For scripts, review every `pev.*` call against `script-api` and verify lifecycle cleanup. No script execution is available in Studio/MCP.
6. `build` and report output path, byte size, and hashes. Never claim runtime success without evidence; state that script/GPU/Inspector behavior was not run in game unless the user reports a playtest.

## Revision conflicts and errors

- `REVISION_CONFLICT`: someone/something changed the project. Call `open_project`, inspect the latest snapshot, reapply your intended minimal changes against the new revision, then re-validate.
- Tool errors are real errors; do not swallow them or pretend a build succeeded. If a diagnostic is caused by a rule in `core-rules.md`, fix the manifest/code rather than bypassing.
- If the MCP server cannot be started (no Node, missing Studio install), use the CLI fallback.

## CLI / offline fallback

When PEV Studio/MCP is unavailable but the repository or Studio package is present:

- Read `docs/AI-EVENT-SPEC.md` in the repository (in a Studio package it is `PEV.Studio/AI-EVENT-SPEC.md`) and `studio/README.md` (bundled at `PEV.Studio/README.md`) as the authoritative text.
- Author `.event` source files as a folder: `manifest.json`, `script/main.js` (or `src/*.cs` for native), `assets/`, optional docs/icon.
- Generate a local host enum catalog outside the repository with `tools/HostEnumCatalog` (zero-data generator source is bundled inside both the repository and `PEV.Studio/tools/HostEnumCatalog/`; a Studio package never bundles the generated catalog document) from your own legal game installation. Pass it explicitly to the packer:
  ```powershell
  python tools/pack_event.py --host-enums "$env:LOCALAPPDATA\PEV\host-enums-r152.json" --check <source-dir>
  python tools/pack_event.py --host-enums "$env:LOCALAPPDATA\PEV\host-enums-r152.json" <source-dir> <output.event>
  ```
  From a Studio package root use `python tools/pack_event.py ...` there. Without `--host-enums` or `PEV_HOST_ENUMS_PATH`, `Enum:` checks fail closed; non-Enum checks still run. The catalog is never committed, embedded or shipped; do not look for it beside the packer.
- Run the packer from the repository root (`tools/pack_event.py`) or from the Studio package root (`PEV.Studio/tools/pack_event.py`). The packer enforces manifest shape/defaults/bounds/Enum/conditions/local assets and rejects symlinks/hardlinks/unlisted risk files. It uses the local r152 host enum catalog for offline Enum checks only when explicitly provided.
- For native tier: build the module DLL in the event folder's `runtime/` (requires .NET SDK/net48 and game `ADOFAI_GAME_DIR`), then pack. Trust approval happens in game; do not auto-approve. TrustGate covers only `runtime/**/*.dll`; revocation takes full effect on the next load/restart and loaded assemblies cannot be unloaded mid-session.
- You cannot call MCP tools from CLI; never simulate or fabricate MCP responses. Tell the user which path you used and that script runtime behavior remains unverified until an in-game playtest.
