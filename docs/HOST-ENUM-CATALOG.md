# Host Enum Catalog (local, not distributed)

`docs/host-enums.json` has been **removed from the current repository tree**. No host enum catalog is committed, embedded, cached in Studio bundles or shipped in any ZIP/event package. Static `Enum:<Name>` validation now uses a catalog generated locally from the user's own legal game installation and passed explicitly at runtime:

- Studio `validate`, the MCP server and other Studio tooling read the path from the `PEV_HOST_ENUMS_PATH` environment variable.
- `tools/pack_event.py` accepts `--host-enums <path>` (which overrides `PEV_HOST_ENUMS_PATH`); nothing is auto-discovered.
- `tools/build_release.py --game-dir <game>` invokes `tools/HostEnumCatalog` against that local installation into a temporary directory outside the repository and passes the catalog explicitly to the build/pack steps.
- `studio/build.mjs --host-enums <path>` (run from `studio/`) uses an explicit local catalog only for a developer self-check. It is never read, embedded or copied into any bundle or ZIP.
- Without an explicitly configured catalog, `Enum:` parameters fail closed as unverifiable; **non-Enum parameters still validate normally**. A configured but missing/malformed catalog is reported and `Enum:` validation fails closed.
- Public CI uses a synthetic, non-game-derived fixture (`studio/tests/host-enums-fixture.ts` and the fixture in `tools/test_v2_suite.py`) and never requires or ships game-derived metadata.

It lets Studio `validate` and the standalone `tools/pack_event.py` reject unknown enum types/members and undefined defaults without loading the game or desktop .NET reflection.

## Local generation

With the .NET SDK (8+, `RollForward=Major`) and your local ADOFAI r152 installation, generate the catalog **outside the repository** using either the repository's `tools/HostEnumCatalog/HostEnumCatalog.csproj` or the identical zero-data generator source bundled inside `PEV.Studio-3.0.0.zip` (`PEV.Studio/tools/HostEnumCatalog/HostEnumCatalog.csproj`), for example:

```powershell
dotnet run --project tools/HostEnumCatalog/HostEnumCatalog.csproj -c Release -- `
  "C:\Program Files (x86)\Steam\steamapps\common\A Dance of Fire and Ice\A Dance of Fire and Ice_Data\Managed" `
  "$env:LOCALAPPDATA\PEV\host-enums-r152.json"
```

An optional third CLI argument overrides the `source.game` label. Then point an explicit consumer at that file:

```powershell
$env:PEV_HOST_ENUMS_PATH = "$env:LOCALAPPDATA\PEV\host-enums-r152.json"   # Studio validate / MCP / pack_event
python tools/pack_event.py --host-enums "$env:LOCALAPPDATA\PEV\host-enums-r152.json" --check <source-dir>
```

Do not write the catalog into the repository, a release output directory or a package, and do not add it to `docs/third-party`. Update local counts and tests only when regenerating for another game build.

## Source and provenance

- Generated for **ADOFAI r152** (`Assembly-CSharp` build `3e8c565`, 2026-12-20) from the **raw CLR metadata** of all `*.dll` files in `A Dance of Fire and Ice_Data/Managed`.
- Generator: [`tools/HostEnumCatalog/Program.cs`](../tools/HostEnumCatalog/Program.cs) using `System.Reflection.Metadata` / `PEReader`. It never loads game/framework assemblies into the generator runtime (desktop reflection would resolve `mscorlib`/`System.Core`/`System.Data` from the desktop framework instead of the copies shipped with the game).
- Reference output for r152: **182 managed files scanned, 110 assemblies contribute enums, 3419 enum types, 32953 members**, plus the filename/SHA-256 of every scanned DLL under `inputs`.
- The catalog covers every managed DLL in `Managed`, which is a superset of assemblies actually loaded by the runtime at a given moment; `System.EnterpriseServices` and similar unreferenced framework assemblies may not be loadable by Core even though their metadata is listed.
- Values are stored as invariant decimal strings to avoid JavaScript 53-bit precision loss. Only type names, member names and numeric values are included; no IL, method bodies, PDBs, local paths, user names or credentials are stored.
- Studio `build.mjs` and `tools/build_release.py` assert that no `host-enums.json`, embedded host-enum payload/marker or bundle reference to a shipped `host-enums.json` appears in Core/Studio ZIPs or event packages.

## Resolution rules and limits

- Built-in aliases `Ease` and `ParticleArcMode` resolve only to `DG.Tweening.Ease` / `UnityEngine.ParticleSystemShapeMultiModeValue` (never a global same-named enum).
- Other names may be unique full names or assembly-qualified names. A full name present in more than one assembly (for example `System.ExceptionArgument` / `System.ExceptionResource`) requires an assembly qualifier; unqualified simple names are accepted only for the stable allowlist `DecPlacementType`, `LevelEventType`, `TileRelativeTo`, `DayOfWeek` (plus alias names); all other enums must be qualified. This avoids false greens caused by runtime assembly-order collisions such as `Type` (non-enum `System.Type`) or `PropertyType`.
- Defaults must be an exact member name or a defined integer; omitted defaults are allowed only when a zero-valued member exists.
- **Core is still authoritative.** The catalog is a snapshot of the user's installation; not-yet-loaded framework assemblies, custom/third-party assemblies, future game updates, assembly-qualified legacy fallback enums and unusual runtime loading contexts can differ. Studio/pack err on the side of requiring qualification/unknown rejection for ambiguity, but also accept metadata from DLLs Core may not have loaded, so differences are tracked in `KNOWN-ISSUES.md`.
- Without a catalog, `Enum:` checks fail closed; Studio/pack cannot verify enum types, members or defaults. Do not replace the catalog with invented data or commit a fixture to production paths.

## Licensing / minimization and historical disclosure

The catalog contains only enum metadata needed to validate author-facing parameter declarations for interoperability with the installed game. It is not game source code or executable content. A locally generated copy is derived from the user's local game installation and is not relicensed by PEV's AGPLv3 project license; users are responsible for generating it from a legal installation for local use.

**Historical disclosure:** earlier versions of this repository tracked `docs/host-enums.json` in the public tree and shipped it inside the Studio ZIP (`PEV.Studio/host-enums.json` and embedded bundles). That is no longer the case: it has been deleted from the current tree and no ZIP/bundle/package distributes it. However, copies from the earlier public tree may persist in git history, caches, archives or third-party mirrors, and redistribution permission under the applicable ADOFAI/Unity terms was never confirmed. Treat those historical copies as an unresolved redistribution risk, not as a cleared current deliverable. No game assemblies or IL are shipped in PEV artifacts.
