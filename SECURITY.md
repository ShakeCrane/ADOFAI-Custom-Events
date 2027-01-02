# Security Policy

PEV is an in-process Unity/ADOFAI mod ecosystem. Native `.event` packages and `PEV.Studio` run code with the user's local privileges, so security reports are taken seriously.

## Supported versions

**v3.0.0 LTS (released 2027-01-02) is the only supported release.** Security fixes are prepared on top of the v3.0.0 LTS line; there is no fixed calendar SLA or EOL date (see [SUPPORTED.md](./docs/SUPPORTED.md)).

All old GitHub Releases have been withdrawn: `lts-2.1.0` and the other old releases remain only as historical git tags with no executable Release, and the `v3.0.0-rc.1` Release and tag have been deleted. Those releases are **not supported or security-recommended**. Cached, mirrored or third-party copies of old builds may still exist and still contain historical behavior (for example the old default-on script simulation); do not use them. `v3.0.0-rc.1` charts containing official event rows must remove and re-add those events or migrate them.

## Reporting a vulnerability

- **GitHub private vulnerability reporting is enabled for this repository.**
- Prefer **GitHub private vulnerability reporting** on the repository (`Security` → `Report a vulnerability`).
- If that is unavailable, open a minimal public issue asking the maintainer to provide a private channel — do not include exploit details, private files or keys in the issue.
- Include affected commit/tag, reproduction steps and impact where possible. Do not test against another person's game installs or charts.

## Security model and known limits (not vulnerabilities by themselves)

- **No script simulation in Studio/MCP.** v3.0.0 LTS exposes no `simulate_script`: the MCP server never executes package JavaScript, the Studio/MCP tool surface has no Node `vm` script-simulation tool, and the historical `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION` escape hatch enables nothing. `validate` is static analysis and `simulate_graph` is a numeric graph preview. Runtime script behavior must be verified by an in-game playtest. The repository keeps a test-only `studio/server/simulate.ts` used by Studio's own automated tests; it is not registered as an MCP tool, is not reachable from the Studio production path, and cannot be enabled by environment variable. Production workspace validation imports `Script` from `node:vm` only for parse-only `new Script(text)` syntax checks; it never calls `runIn*` or executes package JavaScript.
- **Jint sandbox is not an OS sandbox.** Script packages get a Jint ES engine with documented statement/time/memory/API limits and no CLR, Harmony or arbitrary filesystem access. Process-wide script limits are 256 MiB aggregate memory (32 MiB per engine; at most 8 concurrently admitted engines) and 2000 ms aggregate CPU per rolling 5000 ms window with fair-share offender isolation. `Atomics` and `SharedArrayBuffer` are unavailable. Windows time budgets measure current-thread CPU time; non-Windows hosts fall back to wall-clock time.
- **Trust is narrow and local.** Native `.event` packages require user trust. TrustGate is first-use SHA-256 TOFU over the `runtime/**/*.dll` byte set only; it does not cover scripts, assets, manifest entry declarations, authors or the package as a whole. The same DLL-set digest shares one approval. There is no publisher signature, SBOM or provenance attestation. Revocation is persisted, but it takes full effect only on the next load/restart; assemblies already loaded at runtime cannot be unloaded, so revocation is not an immediate kill switch. There is no game-version preflight and no automatic Harmony-conflict rollback test.
- **Trusted native code runs in-process.** Once approved, a native module runs with the user's privileges; the resource caps below apply to the official modules and do not sandbox arbitrary trusted third-party native code. `buildNative: true` runs local `dotnet` on package C# sources and must only be used for reviewed sources.
- **Read-only export context.** Native module export runs in a read-only `scope.export-only` context exposed through `ICoreServices.HasCapability`; manifests must not list that capability, and normal runtime scopes do not advertise it.
- **`Native` event access** deliberately exposes ADOFAI/Unity game types; it is version-bound and outside the permanent compatibility promise.
- **Bounded resources for official modules:**
  - **Scripts:** 256 MiB aggregate memory (32 MiB/engine, at most 8 concurrent engines); 2000 ms aggregate CPU per rolling 5000 ms window; per-call statement and time budgets, bounded overlays/decoration quads/shaders/control keys.
  - **ColorGrading:** 16 MiB per LUT file; LUT cache 8 entries / 12 MiB estimated; 8 active layers per module.
  - **Video:** FFmpeg global concurrency 2, queue 16, wait 60 s; cache 64 entries / 256 MiB; render texture ≤ 8,294,400 pixels per surface, 8 RTs / 128 MiB estimated globally, 16 surfaces per session; only `ffmpeg` resolved from trusted absolute entries of the system PATH (never chart/package/cache folders).
  - **NoiseField:** 12 layers globally and 256 MiB estimated render-texture budget.
  These are bounded best-effort budgets (RT bytes are estimates), not hard OS quotas.
- **Host enum metadata is local-only.** No host enum catalog is committed to the current tree or shipped in any ZIP/bundle. Users generate it locally from their own legal game installation with `tools/HostEnumCatalog`, write it outside the repository and pass it explicitly via `PEV_HOST_ENUMS_PATH` or `--host-enums`. Without a catalog, `Enum:` validation fails closed while non-Enum checks still run. Previously published copies of `docs/host-enums.json` may persist in git history, caches or mirrors; their redistribution permission under the applicable ADOFAI/Unity terms has not been confirmed and they are not a current deliverable. See [HOST-ENUM-CATALOG.md](./docs/HOST-ENUM-CATALOG.md).
- **Known inspector boundaries.** The host no longer force-hides `decorationImage`/`maskingTarget` on ordinary carriers, but three official manifests use `hideNative` for native semantics their custom renderers do not implement: BlackHole (`blendMode/maskingType/maskingTarget`), Video (`maskingType/maskingTarget/syncFloorDepth`), NoiseField (`blendMode`). Do not claim all native fields are returned. See [KNOWN-ISSUES.md](./docs/KNOWN-ISSUES.md).

For current limitations, residual risks and evidence limits, see [docs/KNOWN-ISSUES.md](./docs/KNOWN-ISSUES.md).
