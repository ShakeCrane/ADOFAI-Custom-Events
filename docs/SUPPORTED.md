# Supported environment (provisional)

This page is the support matrix for the re-issue of `3.0.0`. If this page and the [Translator Contract](./TRANSLATOR-CONTRACT.md) conflict, the Contract wins.

| Item | Current supported value |
|---|---|
| OS | Windows x64 |
| Game | *A Dance of Fire and Ice*, Steam build r152 (`Assembly-CSharp` build `3e8c565`, 2026-12-20) — the build recorded by all current candidate evidence logs. r150 was the earlier audit baseline and has not been validated against the current candidate. |
| Unity | 6000.3.25f1 |
| Mod loader | Unity Mod Manager 0.33.0.0 (recorded by current candidate evidence logs) |
| PEV product | `3.0.0` is reserved, not currently released |
| Contract | Translator Contract 1 (the runtime `ICoreServices.ContractVersion == 2` is the Contracts ABI version, not the Translator Contract number) |
| Storage | `pev3:` plus read-only `pev2:` compatibility |
| Manifest schema | 2 |

**Current status:** no LTS support window is active. The previous `v3.0.0` release was withdrawn. GitHub `Latest` still points to the historical `lts-2.1.0` release, whose Studio bundle carries the old default-on `simulate_script`; it is not a supported or security-recommended build (see [SECURITY.md](../SECURITY.md)). A future release must pass the Contract gates; after that this file will record the supported game build(s), known incompatibilities, upgrade/rollback notes and the end-of-support condition.

`v3.0.0-rc.1` is a historical pre-release and is **not supported**: its seven event packages use manifest version 3.0.0 and their locks are not in the current compatibility list. Charts saved with rc.1 must remove and re-add the affected events.

Not promised: arbitrary future game versions, non-Windows platforms, or direct `Native`/Unity API compatibility. The target is to keep game adaptation in the Host adapter while the developer language stays additive; **Core still has direct game/Unity/Harmony dependencies today** (see KNOWN-ISSUES), so the “game updates only touch the adapter layer” promise is not yet achieved and `3.0.0` is not released.
