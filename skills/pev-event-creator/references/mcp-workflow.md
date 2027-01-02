# MCP and CLI Workflow Reference

## Connecting

PEV Studio's MCP server is bundled at `PEV.Studio/studio/server/mcp.mjs` (stdio transport). A client connects by launching that file with Node.js >= 22.18 with `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION` unset. The MCP server exposes `get_capabilities`, `get_reference`, prompts `design_event`/`audit_event`, and the project tools below.

The server instructions tell an agent to follow this skill's grilling protocol, call `get_capabilities` first, and never run `simulate_script` by default. The skill is bundled at `PEV.Studio/skills/pev-event-creator/SKILL.md`.

## Tool contract (names and arguments)

All project names are short stable strings. `revision` is the opaque string returned by the latest `open_project`/write/build response. Every write/build call must use the latest revision.

### Discovery (read-only)

- `get_capabilities {}` → core/Studio versions, templates (`pulse|shake|spectrum|blank|showcase`), examples (7 official `.event` names), node catalog, capabilities, callbacks, control keys, native actions, categories, param type notes, sandbox limits, intent matrix, reference topics, `skill` path, authoring protocol.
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
- `validate {name}` → `{revision, valid, diagnostics}` without building.
- `compile_graph {name, id}` → generated JS for a graph event without detaching it.
- `simulate_graph {name, id, seconds?, bpm?, params?, spectrum?}` → deterministic graph preview (camera/overlays), read-only.
- `simulate_script {name, id, ...}` → **disallowed by default**. Returns an error unless a human set `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION=1`. Never request or enable it for untrusted code. If a human explicitly opted in for a self-authored/audited script, it can test lifecycle callbacks; still report that Node `vm` is not a sandbox.
- `build {name, revision, buildNative?}` → `{output path, size, hashes}`. Default `buildNative:false`. Set true only for trusted native C# sources when `ADOFAI_GAME_DIR` and the net48 toolchain are configured.

### Prompts

- `design_event {idea, preferNoPrompt?: yes|no|auto, language?: zh-CN|en|ja|ko}` — intent-aligned event design prompt.
- `audit_event {projectName}` — systematic audit prompt over manifest, lifecycle, resources, native fidelity.

## Recommended call sequence

1. `get_capabilities` → `get_reference` (overview, manifest, and script-api or native-contracts + cookbook).
2. `list_projects`/`open_project` if editing; otherwise `create_project` or `import_package` or use existing PEV Studio project created by the user.
3. Compose manifest + sources (see `core-rules.md`). Use `apply_changes({dryRun:true})`, review diagnostics/diff, then commit the same changes on the current revision.
4. `validate` → fix until `valid:true` (zero errors). Re-read diagnostics; warnings need judgment.
5. `compile_graph`/`simulate_graph` for graph-authored events. For scripts, review every `pev.*` call against `script-api` and verify lifecycle cleanup.
6. `build` and report output path, byte size, and hashes. Never claim runtime success without evidence.

## Revision conflicts and errors

- `REVISION_CONFLICT`: someone/something changed the project. Call `open_project`, inspect the latest snapshot, reapply your intended minimal changes against the new revision, then re-validate.
- Tool errors are real errors; do not swallow them or pretend a build succeeded. If a diagnostic is caused by a rule in `core-rules.md`, fix the manifest/code rather than bypassing.
- If the MCP server cannot be started (no Node, missing Studio install), use the CLI fallback.

## CLI / offline fallback

When PEV Studio/MCP is unavailable but the repository or Studio package is present:

- Read `docs/AI-EVENT-SPEC.md` in the repository (in a Studio package it is `PEV.Studio/AI-EVENT-SPEC.md`) and `studio/README.md` (bundled at `PEV.Studio/studio/README.md`) as the authoritative text.
- Author `.event` source files as a folder: `manifest.json`, `script/main.js` (or `src/*.cs` for native), `assets/`, optional docs/icon.
- Validate and pack with the bundled Python packer:
  ```powershell
  python tools/pack_event.py --check <source-dir>
  python tools/pack_event.py <source-dir> <output.event>
  ```
- Run the packer from the repository root (`tools/pack_event.py`) or from the Studio package root (`PEV.Studio/tools/pack_event.py`); the catalog sits beside them at `docs/host-enums.json` or `PEV.Studio/host-enums.json`. The packer enforces manifest shape/defaults/bounds/Enum/conditions/local assets and rejects symlinks/hardlinks/unlisted risk files. It uses the r152 host enum catalog for offline Enum checks.
- For native tier: build the module DLL in the event folder's `runtime/` (requires .NET SDK/net48 and game `ADOFAI_GAME_DIR`), then pack. Trust approval happens in game; do not auto-approve.
- You cannot call MCP tools from CLI; never simulate or fabricate MCP responses. Tell the user which path you used.
