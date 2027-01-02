# Core Rules Reference (PEV v3.0.0 LTS)

Authoritative full spec: `docs/AI-EVENT-SPEC.md`; highest contract: `docs/TRANSLATOR-CONTRACT.md`; status/residuals: `docs/KNOWN-ISSUES.md`. This reference summarizes what the skill needs for authoring.

## Status and promise

PEV **v3.0.0 LTS** was released on 2027-01-02. The developer language is Contract 1: names/semantics are additive-only; the frozen specification (Contract/ABI, `pev.*`, manifest/storage, official-event public surface and MCP public surface) is the core of the promise. Core/Host internal implementation is **not** frozen and may be adapted when a future ADOFAI/Unity update requires it. There is no fixed calendar SLA or EOL date.

Supported scope: Contract 1 events plus old 2.0/2.1 packages and charts. `v3.0.0-rc.1` is a historical pre-release and is **not supported** — its Release/tag were deleted and old rc.1 charts containing official event rows must remove and re-add those events or migrate them. Old GitHub Releases (including `lts-2.1.0`) have been withdrawn and survive only as historical git tags. Core still carries direct game/Unity references and compatibility debt, so do not promise more than the docs do.

## Two carrier kinds

- `kind:"action"` — lives on a tile floor; persisted as an `EditorComment` row whose comment begins `@PEV2 ` followed by JSON. Good for triggered camera/audio/rule effects. `angleOffset` (if declared) must be `Float`.
- `kind:"decoration"` — lives as a native decoration row; default `decoration.nativeType` is `AddDecoration`, optional `AddParticle`/`AddText`/`AddObject` (exact case). Payload is a trailing `pev3:<base64url>` token in native `tag`; `decoration.defaultTag` MUST be `""` or omitted. `eventType`/`floor`/`active`/`visible`/`locked`/`selectTarget`/`__pevUid` and names starting `__pev` are reserved on all events; `decorationImage` and `maskingTarget` are additionally reserved on decorations. Do NOT add custom `groups` to decoration manifests (native family uses its own groups).

### `hideNative` boundary (disclosed, do not overclaim)

The PEV host **no longer force-hides** `decorationImage` or `maskingTarget` on ordinary carriers. However, three official manifests deliberately use `hideNative` for native semantics their custom renderers do not implement:

- `BlackHole.event`: `blendMode`, `maskingType`, `maskingTarget`
- `Video.event`: `maskingType`, `maskingTarget`, `syncFloorDepth`
- `NoiseField.event`: `blendMode`

These are explicit v3.0.0 LTS specification boundaries, not a promise that all native fields are returned. For your own events, hide a native field only where your renderer genuinely does not implement its native semantics, and tell the user which fields are hidden. Never write "all native fields returned" or "fully player-owned" without qualification.

## Tiers

- `script` (Light): JS in Jint sandbox, zero compile/zero trust prompt. Prefer it. No CLR access, no Harmony, no arbitrary host filesystem.
- `native`: C# DLL (`runtime/<Name>.dll` + `runtime.entryType`), requires user trust approval. TrustGate is first-use SHA-256 TOFU over the **`runtime/**/*.dll` byte set only**; it does not cover scripts, assets, manifest entry declarations, authors or the package as a whole. The same DLL-set digest shares one approval. Revocation is persisted but takes full effect only on the next load/restart, and already-loaded assemblies cannot be unloaded while the game runs. Once trusted, native code runs in-process with the user's privileges. Use for real native capabilities such as `ICameraPassHost`, GPU compute, custom native audio/judgment/editor widgets.
- `hybrid`: JS + **required** native DLL, i.e. both `runtime.script` and `runtime.assembly`/`runtime.entryType` must be valid; same native trust requirement applies.
- `capabilities.required/optional`: script tier may only require `storage.*` and `runtime.stable-floor-order`; editor/export capabilities go in `optional`; `scope.export-only` is runtime-only and must not be declared in manifests.

## Manifest schema 2 essentials

```json
{
  "schema": 2,
  "packageId": "com.author.effect",
  "version": "1.0.0",
  "name": {"en": "My Effect", "zh-CN": "我的效果", "ja": "マイ効果", "ko": "내 효과"},
  "runtime": {"tier": "script", "script": "script/main.js"},
  "params": []
}
```

Multi-event packages use `"events":[{...}]`; top-level event fields may be shared. Package/event IDs are stable lowercase namespaced identifiers, no whitespace/control/slash/colon; `pev.missing` reserved.

Manifest parameter types (only these plus `Enum:<Name>`): `Float`, `Int`, `Rating`, `Bool`, `String`, `LongString` (`Text` legacy alias), `Color`, `Choice`, `Enum:<Name>`, `Tile`, `Vector2`, `FloatPair`, `File`, `Note`.

- `Float`: finite Single-range number; `min/max` finite Single range; `unit` string.
- `Int`: exact JSON integer in Int32; `min/max` exact Int32.
- `Rating`: finite number that host `Convert.ToInt32` can round into Int32; `min/max` exact Int32.
- `Bool`: boolean.
- String/LongString/Color/File: strings. `File` always gets host `fileType` (fileKind, default Audio). Studio additionally checks hex color and safe chart-relative paths.
- `Vector2`: `[x,y]` two Single-range finite numbers; min/max rejected.
- `FloatPair`: `[a,b]` two Single-range finite numbers; **default is required**; min/max finite Single range.
- `Tile`: `[intOffset, "Start"|"ThisTile"|"End"]` exact case; bounds Int32.
- `Choice`: 1..64 unique option keys matching `^[A-Za-z_][A-Za-z0-9_]{0,63}$`, not `value__`; default exactly matches a key. Options are strings or `{value,label}`; present non-null object `value` must be string (Core/pack ignore null/missing/empty entries; Studio flags them). No min/max. Process-wide dynamic enum budget is 4096 distinct (options order + labels); chart loader preflights per package and isolates over-budget packages without consuming slots. Order changes create a new type.
- `Enum:<Name>`: exact member name or defined integer; numeric strings/floats/combinations rejected; default optional only if 0 is defined. Aliases `Ease`, `ParticleArcMode`; full names or assembly-qualified names supported; unqualified simple names are limited to stable allowlist (`DecPlacementType`, `LevelEventType`, `TileRelativeTo`, `DayOfWeek`) and duplicate full names (`System.ExceptionResource`/`System.ExceptionArgument`) need assembly qualifier. Unknown/unresolved/non-enum rejected. Legacy unparseable AQN accepted only with valid options/default fallback Choice.
- **Local catalog for static `Enum:` checks:** Studio `validate`, the MCP server and `tools/pack_event.py` can verify `Enum:` types/members/defaults only against an explicitly configured local host enum catalog. No catalog is committed, bundled or auto-discovered. Generate it with `tools/HostEnumCatalog` (zero-data source bundled in both the repository and `PEV.Studio/tools/HostEnumCatalog/`) from the user's own legal ADOFAI r152 installation into a directory **outside the repository**, then pass it via `PEV_HOST_ENUMS_PATH` (Studio/MCP process environment) or `--host-enums <path>` (`pack_event.py`; `studio/build.mjs --host-enums` for a local self-check). Without a catalog, `Enum:` parameters fail closed as unverifiable while non-Enum types still validate. Never fabricate or commit a catalog; reference counts for r152 are 182 Managed DLLs / 110 enum-bearing assemblies / 3419 enums / 32953 members. Historical public copies of `docs/host-enums.json` are a disclosed risk, not a current deliverable.
- `Note`: read-only localized banner; uses `text`/`note` locale map; no runtime value.

Ordering/metadata: `order` Int32 or null; `hidden` boolean or null; `unit`/`group`/`fileKind`/`fileType` string or null. Malformed types are manifest errors.

## Visibility conditions

`showIf`/`hideIf` are even arrays of `[paramName, compareValue, ...]`. As an object property, null is treated as omitted; array elements must be scalar (null/object/array rejected).

- Declared parameter references only; decoration manifests may additionally reference undeclared native fields that **exist on that `nativeType` family** (r152 sets: AddDecoration 20, AddText 13, AddParticle 12, AddObject 11). E.g. AddParticle has no `opacity/tile/hitbox*`; AddText has no `tile/hitbox*`; AddObject has no `color/opacity/tile/hitbox*`.
- `Int`/`Rating` targets require an Int32-compatible text; `Float` requires finite number text; `Bool` accepts exact `true`/`false`/`Enabled` (JSON booleans normalize lowercase); native `rotation/opacity/failHitboxRotation` are Float, `depth` is Int. Numeric JSON values are formatted invariant (locale independent).
- PEV enforces strict AND across pairs for decoration owned rules (including Color/LongString conditions the host does not evaluate natively).

## Assets, limits, and collection

- Package ZIP: <=4096 entries, <=128 MiB expanded/compressed total, <=2 MiB directory, manifest <=2 MiB, script <=4 MiB, icon <=8 MiB, each file <=64 MiB, <=64 runtime DLLs with unique basenames.
- Canonical `/` paths, no leading `/`, `..`, control chars or Windows device names; no symlinks/reparse points/hard links.
- `pack_event.py` preserves arbitrary resource layouts (`shaders/`, `locales/`, `data/`, `Assets/`, extensionless `LICENSE`/`NOTICE`, `dialog.log.json` etc) and excludes dev artifacts, case-insensitive `bin/obj/.vs/__pycache__`, hidden/system entries, dotfiles, known secret/log/rotation/backup/cache suffixes and sensitive names. This is credential hygiene, not content DLP; never put secrets in assets.
- `File` params describe chart-relative external files (e.g. videos); package-local assets are read through `IVirtualAssets`/`ScriptSandbox` APIs. Declare external sidecars via `IExportAssetProvider` when not represented by `File`.

## Runtime resource limits (v3.0.0 LTS)

- **Scripts (Jint):** per-engine 32 MiB; process-wide aggregate memory **256 MiB** and at most **8 concurrently admitted engines** (32 MiB each; a 9th engine faults on init); aggregate CPU **2000 ms per rolling 5000 ms window** across all live engines with fair-share offender isolation; per-call 200,000 statements and the documented phase budgets. On Windows, time budgets measure current-thread CPU time; non-Windows falls back to wall-clock time. `Atomics`/`SharedArrayBuffer` are unavailable. Sandbox limits are not an OS sandbox.
- **ColorGrading:** LUT single file **16 MiB** read limit; LUT cache **8 entries / 12 MiB estimated**; **8 active layers per module** (extra layers rejected or oldest evicted with a warning).
- **Video:** FFmpeg global concurrency **2**, queue **16**, queue wait **60 s**; frame cache **64 entries / 256 MiB**; render texture per surface **≤ 8,294,400 pixels** (larger sources downscaled); global **8 RTs / 128 MiB estimated**; **16 video surfaces per session**; only `ffmpeg` resolved from trusted absolute entries of the system PATH (never from chart/package/cache folders).
- **NoiseField:** **12 depth layers globally** and **256 MiB estimated render-texture budget** process-wide; over-limit layers are reclaimed if idle, otherwise rejected or skipped with a rate-limited warning.
- These caps bound the official modules and script sandbox; trusted third-party native code is not sandboxed by them. Report when a design intentionally approaches a limit.

## Documentation and localization

Manifest `name`, parameter `label`, option labels, groups, event names, Note text, decoration `listName` accept either plain strings or locale maps. Keys normalize: `en`/`English`, `zh-CN`/`zh`/`ChineseSimplified`, `zh-TW`/`ChineseTraditional`, `ja`/`Japanese`, `ko`/`Korean`. See `localization.md`.
