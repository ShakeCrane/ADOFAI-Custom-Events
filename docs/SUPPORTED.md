# Supported environment (provisional)

This page is the support matrix for the re-issue of `3.0.0`. If this page and the [Translator Contract](./TRANSLATOR-CONTRACT.md) conflict, the Contract wins.

| Item | Current supported value |
|---|---|
| OS | Windows x64 |
| Game | *A Dance of Fire and Ice*, Steam build r150 (`Assembly-CSharp` current audit snapshot) |
| Unity | 6000.3.25f1 |
| Mod loader | Unity Mod Manager 0.27.x |
| PEV product | `3.0.0` is reserved, not currently released |
| Contract | Translator Contract 1 |
| Storage | `pev3:` plus read-only `pev2:` compatibility |
| Manifest schema | 2 |

**Current status:** no LTS support window is active. The previous `v3.0.0` release was withdrawn. A future release must pass the Contract gates; after that this file will record the supported game build(s), known incompatibilities, upgrade/rollback notes and the end-of-support condition.

Not promised: arbitrary future game versions, non-Windows platforms, or direct `Native`/Unity API compatibility. Game updates are handled in the Host adapter; the developer language stays additive.
