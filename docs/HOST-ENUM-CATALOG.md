# Host Enum Catalog (`docs/host-enums.json`)

`docs/host-enums.json` is a static validation catalog for `Enum:<Name>` manifest parameters. It lets Studio `validate` and the standalone `tools/pack_event.py` reject unknown enum types/members and undefined defaults without loading the game or desktop .NET reflection.

## Source and provenance

- Generated for **ADOFAI r152** (`Assembly-CSharp` build `3e8c565`, 2026-12-20) from the **raw CLR metadata** of all `*.dll` files in `A Dance of Fire and Ice_Data/Managed`.
- Generator: [`tools/HostEnumCatalog/Program.cs`](../tools/HostEnumCatalog/Program.cs) using `System.Reflection.Metadata` / `PEReader`. It never loads game/framework assemblies into the generator runtime (desktop reflection would resolve `mscorlib`/`System.Core`/`System.Data` from the desktop framework instead of the copies shipped with the game).
- Current output: **182 managed files scanned, 110 assemblies contribute enums, 3419 enum types, 32953 members**, plus the filename/SHA-256 of every scanned DLL under `inputs`.
- The third CLI argument overrides the `source.game` label (defaults to `ADOFAI r152 (Assembly-CSharp build 3e8c565)`); update it and the counts here when regenerating for another game build. The catalog covers every managed DLL in `Managed`, which is a superset of assemblies actually loaded by the runtime at a given moment; `System.EnterpriseServices` and similar unreferenced framework assemblies may not be loadable by Core even though their metadata is listed.
- Values are stored as invariant decimal strings to avoid JavaScript 53-bit precision loss. Only type names, member names and numeric values are included; no IL, method bodies, PDBs, local paths, user names or credentials are stored.

## Regeneration

With the .NET SDK and a local r152 installation:

```powershell
dotnet run --project tools/HostEnumCatalog/HostEnumCatalog.csproj -c Release -- `
  "D:\Program Files (x86)\Steam\steamapps\common\A Dance of Fire and Ice\A Dance of Fire and Ice_Data\Managed" `
  docs/host-enums.json
npm --prefix studio run docs
npm --prefix studio run check
```

Then rebuild Studio/release artifacts and update the counts in this document and `KNOWN-ISSUES` if the game version changes. `studio/build.mjs` embeds the JSON into the bridge/MCP bundles and copies it next to `tools/pack_event.py` in the Studio ZIP; `tools/build_release.py` verifies the ZIP copy is byte-identical to `docs/host-enums.json`.

## Resolution rules and limits

- Built-in aliases `Ease` and `ParticleArcMode` resolve only to `DG.Tweening.Ease` / `UnityEngine.ParticleSystemShapeMultiModeValue` (never a global same-named enum).
- Other names may be unique full names or assembly-qualified names. A full name present in more than one assembly (for example `System.ExceptionArgument` / `System.ExceptionResource`) requires an assembly qualifier; unqualified simple names are accepted only for the stable allowlist `DecPlacementType`, `LevelEventType`, `TileRelativeTo`, `DayOfWeek` (plus alias names); all other enums must be qualified. This avoids false greens caused by runtime assembly-order collisions such as `Type` (non-enum `System.Type`) or `PropertyType`.
- Defaults must be an exact member name or a defined integer; omitted defaults are allowed only when a zero-valued member exists.
- **Core is still authoritative.** The catalog is a snapshot of r152; not-yet-loaded framework assemblies, custom/third-party assemblies, future game updates, assembly-qualified legacy fallback enums and unusual runtime loading contexts can differ. Studio/pack err on the side of requiring qualification/unknown rejection for ambiguity, but also accept metadata from DLLs Core may not have loaded, so differences are tracked in `KNOWN-ISSUES.md`.

## Licensing / minimization note

The catalog contains only enum metadata needed to validate author-facing parameter declarations for interoperability with the installed game. It is not game source code or executable content. It is derived from the user's local game installation and is not relicensed by PEV's AGPLv3 project license. **It is already tracked in this public repository and shipped in the Studio ZIP (`PEV.Studio/host-enums.json` and embedded bundles); confirmation under the applicable ADOFAI/Unity terms is an open compliance blocker tracked in `KNOWN-ISSUES.md`**. Until that confirmation is recorded, maintainers should not treat public redistribution as legally cleared; an alternative is to move the catalog out of release artifacts and require local generation. No game assemblies or IL are shipped in PEV artifacts.
