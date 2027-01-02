# Final Review Checklist

Before delivering an event, confirm every applicable item. Report pass/fail concisely and include file paths/hashes.

## Manifest

- [ ] `schema:2`, valid lowercase package/event IDs, package `version`, `runtime.tier` (`script|native|hybrid`) with matching `runtime.script`/`runtime.assembly`/`runtime.entryType`.
- [ ] `name` localized in requested locales (`en`, `zh-CN`, `ja`, `ko`); parameter labels localized where used; no control characters.
- [ ] Only documented param types plus explicit `Enum:`; strict defaults/bounds: Float finite Single, Int exact Int32, Rating host-Int32-convertible, Bool boolean, strings, Vector2/FloatPair two finite Single values, FloatPair default present, Tile exact Int32 + case-sensitive direction; bounds only on Int/Rating/Tile (Int32) or Float/FloatPair (Single), min<=max; invalid metadata types rejected.
- [ ] `Choice`: 1..64 unique identifier keys, default matches exactly, no min/max, budget-aware (4096 process cap; option order matters); `Enum:` type/member/default resolvable, no invalid numeric-string defaults, assembly qualifier for ambiguous full names.
- [ ] If `Enum:` is used: a user-generated local host enum catalog is explicitly configured (`PEV_HOST_ENUMS_PATH` or `--host-enums`) and generated outside the repository from the user's own legal game installation; no catalog was fabricated, committed or shipped; without it `Enum:` validation fails closed (non-Enum checks still work).
- [ ] `showIf`/`hideIf` even scalar arrays; references declared params or native fields existing on the selected `nativeType` family; comparison types valid (Int/Rating Int32, Float finite, Bool true/false/Enabled).
- [ ] Reserved names avoided; `decoration.defaultTag` empty; no custom groups on decorations; `nativeType` exact case; `hideNative` only where genuinely unsupported by the renderer and disclosed to the user. Three official packages hide `BlackHole: blendMode/maskingType/maskingTarget`, `Video: maskingType/maskingTarget/syncFloorDepth`, `NoiseField: blendMode` — do not claim all native fields are returned.

## Behavior

- [ ] `action` on tile carries `@PEV2` via editor/PEV, not hand-edited raw comments; `decoration` carrier token is managed by PEV, player tag preserved, `decorationImage`/`maskingTarget` not grabbed (the host no longer force-hides them on ordinary carriers).
- [ ] Native inheritance: position/rotation/scale/depth/parallax/masking respected; `100% = [100,100]` = 1×1 tile for decorations; native renderer transform handles pivot offset.
- [ ] Lifecycle: cleanup in rewind/dispose, `isStartReplay` guard on one-shot triggers, pause behavior, deterministic rewind, no stale timers/visuals/controls.
- [ ] Resource bounds: overlays/decoration quads/shaders/control keys within sandbox limits; no unbounded growth per frame/instance; assets packaged. Process-wide script limits: 256 MiB aggregate memory (32 MiB/engine, at most 8 concurrent engines), 2000 ms aggregate CPU per rolling 5000 ms window. Official module caps: ColorGrading LUT 16 MiB file / cache 8 entries / 12 MiB / 8 active layers; Video FFmpeg 2 concurrent / queue 16 / 60 s wait / cache 64 entries / 256 MiB / RT ≤ 8,294,400 px / 8 RT / 128 MiB / 16 surfaces per session; NoiseField 12 layers / 256 MiB estimated RT. `Atomics`/`SharedArrayBuffer` are unavailable.
- [ ] Script: only documented `pev.*` APIs from `script-api`; no host escape attempts; **no script simulation attempted or requested** — LTS Studio/MCP has no `simulate_script`, no Node `vm` script-simulation tool and no opt-in environment variable. Do not rely on runtime execution inside Studio.
- [ ] Native: `IPevEventModule` contract implemented; `session.ResourceOwnerId` used; editor/export capabilities in `capabilities.optional`; runtime folder contains only intended DLL(s); trust warning explained to the user (runtime/**/*.dll first-use SHA-256 TOFU only; does not cover scripts/assets/authors; revocation takes full effect next load/restart; loaded assemblies cannot be unloaded); no `buildNative` for untrusted code.

## Verification & delivery

- [ ] `validate` returns zero errors (list warnings and explain/accept them). State explicitly that `validate` is static and does not run scripts.
- [ ] Graph events: `compile_graph` and/or `simulate_graph` (numeric graph preview only) run; script inspected manually end-to-end. No script simulation exists — runtime behavior is unverified by Studio.
- [ ] `build` returns output path, size, hashes; verify `.event` includes expected manifest/sources/assets and passes `pack_event.py --check` when CLI is available.
- [ ] No secrets, local paths, temporary logs, or machine-specific files inside the `.event`; source files/docs contain no private data; no host enum catalog inside the package or repository.
- [ ] Report: what was built, tier/kind, parameter summary, locales, validation/build outputs, hidden native fields if any, and any limitations/unverified runtime behavior. Do not claim the event is officially certified, do not claim unverified GPU/Inspector behavior, and do not claim v3.0.0-rc.1 or other withdrawn builds are supported.
