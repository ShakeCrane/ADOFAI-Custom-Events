# Final Review Checklist

Before delivering an event, confirm every applicable item. Report pass/fail concisely and include file paths/hashes.

## Manifest

- [ ] `schema:2`, valid lowercase package/event IDs, package `version`, `runtime.tier` (`script|native|hybrid`) with matching `runtime.script`/`runtime.assembly`/`runtime.entryType`.
- [ ] `name` localized in requested locales (`en`, `zh-CN`, `ja`, `ko`); parameter labels localized where used; no control characters.
- [ ] Only documented param types plus explicit `Enum:`; strict defaults/bounds: Float finite Single, Int exact Int32, Rating host-Int32-convertible, Bool boolean, strings, Vector2/FloatPair two finite Single values, FloatPair default present, Tile exact Int32 + case-sensitive direction; bounds only on Int/Rating/Tile (Int32) or Float/FloatPair (Single), min<=max; invalid metadata types rejected.
- [ ] `Choice`: 1..64 unique identifier keys, default matches exactly, no min/max, budget-aware (4096 process cap; option order matters); `Enum:` type/member/default resolvable, no invalid numeric-string defaults, assembly qualifier for ambiguous full names.
- [ ] `showIf`/`hideIf` even scalar arrays; references declared params or native fields existing on the selected `nativeType` family; comparison types valid (Int/Rating Int32, Float finite, Bool true/false/Enabled).
- [ ] Reserved names avoided; `decoration.defaultTag` empty; no custom groups on decorations; `nativeType` exact case; `hideNative` only where genuinely unsupported and disclosed to the user.

## Behavior

- [ ] `action` on tile carries `@PEV2` via editor/PEV, not hand-edited raw comments; `decoration` carrier token is managed by PEV, player tag preserved, `decorationImage`/`maskingTarget` not grabbed.
- [ ] Native inheritance: position/rotation/scale/depth/parallax/masking respected; `100% = [100,100]` = 1×1 tile for decorations; native renderer transform handles pivot offset.
- [ ] Lifecycle: cleanup in rewind/dispose, `isStartReplay` guard on one-shot triggers, pause behavior, deterministic rewind, no stale timers/visuals/controls.
- [ ] Resource bounds: overlays/decoration quads/shaders/control keys within sandbox limits; no unbounded growth per frame/instance; assets packaged.
- [ ] Script: only documented `pev.*` APIs from `script-api`; no host escape attempts; no `simulate_script` used by default.
- [ ] Native: `IPevEventModule` contract implemented; `session.ResourceOwnerId` used; editor/export capabilities in `capabilities.optional`; runtime folder contains only intended DLL(s); trust warning explained to user; no `buildNative` for untrusted code.

## Verification & delivery

- [ ] `validate` returns zero errors (list warnings and explain/accept them).
- [ ] Graph events: `compile_graph` and/or `simulate_graph` run; script inspected manually (or human explicitly opted into unsafe simulation).
- [ ] `build` returns output path, size, hashes; verify `.event` includes expected manifest/sources/assets and passes `pack_event.py --check` when CLI is available.
- [ ] No secrets, local paths, temporary logs, or machine-specific files inside the `.event`; source files/docs contain no private data.
- [ ] Report: what was built, tier/kind, parameter summary, locales, validation/build outputs, and any limitations/unverified runtime behavior. Do not call the result LTS or claim unverified GPU/Inspector behavior.
