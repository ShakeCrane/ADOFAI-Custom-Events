# Supported environment (v3.0.0 LTS)

This page is the support matrix for **v3.0.0 LTS, released 2027-01-02**. If this page and the [Translator Contract](./TRANSLATOR-CONTRACT.md) conflict, the Contract wins. Release checksums, build reports and in-game evidence are collected in the [v3.0.0 LTS release evidence](./evidence/2027-01-02-v3.0.0-release/README.md).

| Item | Supported value |
|---|---|
| OS | Windows x64 |
| Game | *A Dance of Fire and Ice*, Steam build r152 (`Assembly-CSharp` build `3e8c565`, 2026-12-20) |
| Unity | 6000.3.25f1 |
| Mod loader | Unity Mod Manager 0.33.0.0 |
| PEV product | **v3.0.0 LTS**, released 2027-01-02 |
| Release assets | `PEV.Core-3.0.0.zip` (Core + Host), `PEV.Studio-3.0.0.zip`, seven official `.event` packages, `SHA256SUMS.txt` |
| Contract | Translator Contract 1 (the runtime `ICoreServices.ContractVersion == 2` is the Contracts ABI version, not the Translator Contract number) |
| Storage | `pev3:` plus read-only `pev2:` compatibility |
| Manifest schema | 2 |

## Maintenance promise

- **The frozen specification is the core of the promise.** Contract 1, the Contracts ABI, `pev.*`, manifest/storage rules, the official-event public surface and the MCP public surface are additive-only; old events keep working within Contract 1.
- **Core/Host internals are not frozen.** If a future ADOFAI or Unity update requires adaptation, maintaining the Host/Core adaptation is in scope; internal classes, private mappings and implementation details may change without changing the developer language.
- **No fixed calendar SLA or EOL date is promised.** There is no contractual response-time or end-of-support date; game updates are handled on a best-effort maintenance basis, and security reports follow [SECURITY.md](../SECURITY.md).
- **Native escape hatch.** `Native` access and direct use of ADOFAI/Unity types are version-bound and outside the permanent compatibility promise (see Contract §2.1).

## Compatibility scope

- **Supported:** Contract 1 events; old 2.0/2.1 packages and charts (read-only `pev2:` compatibility and legacy lock fields); the seven official 3.0.0 packages.
- **Not supported: `v3.0.0-rc.1`.** It is a historical pre-release; its Release and tag have been deleted. Its seven event packages and their locks are not in the compatibility list. Charts saved with rc.1 that contain official event rows must remove and re-add those events, or migrate them explicitly.
- **Withdrawn Releases:** the 2026-12-31 `v3.0.0` release and all other old GitHub Releases (including `lts-2.1.0`) have been withdrawn. Old releases such as `lts-2.1.0` remain only as historical git tags with no executable Release. Do not use cached, mirrored or third-party copies of those builds.

## Not promised

- Arbitrary future game versions without adaptation, non-Windows platforms, or direct `Native`/Unity API compatibility.
- That every native inspector field is returned: three official manifests deliberately hide native fields via `hideNative` because their custom renderers do not implement those native semantics (see [KNOWN-ISSUES](./KNOWN-ISSUES.md)).
- Permanent resource isolation for trusted third-party native code; the documented resource caps apply to the script sandbox and the official native modules.

Known limitations, residual risks and evidence limits are maintained in [KNOWN-ISSUES.md](./KNOWN-ISSUES.md).
