# Script and Native Reference

## JavaScript tier (`pev.*`)

Read the generated `script-api` reference from MCP `get_reference({topic:"script-api"})` or `docs/AI-EVENT-SPEC.md` before using any API. Key rules:

- Script runs in an isolated Jint sandbox per phase (compile, playback, editor preview) with unique `ResourceOwnerId`; 32 MiB per engine, bounded statements/time, no CLR access. `Atomics` and `SharedArrayBuffer` are unavailable. Never try to access Node/CLR/file system or escape the sandbox.
- Process-wide script budgets: aggregate memory **256 MiB** (32 MiB/engine, at most **8 concurrently admitted engines**; extra engines fault on init) and aggregate CPU **2000 ms per rolling 5000 ms window** across all live engines. When the aggregate CPU budget is exceeded, the caller whose own sample total exceeds its fair share is isolated while light peers keep running. On Windows time budgets measure current-thread CPU time (kernel+user); non-Windows falls back to monotonic wall-clock time. Tight empty loops are normally isolated first by the 200,000 statements-per-call limit.
- Lifecycle callbacks: `onCompile(instances)`, `onStart(instances)`, `onTrigger(instance, ctx)`, `onUpdate(ctx)`, `onLateUpdate(ctx)`, `onPause(paused)`, `onRewind(ctx)`, `onDispose()`, optional `onEditorPreview(instances, dt)`.
- Use `ctx.isStartReplay` guards on one-shot effects; reset all visuals/controls/audio in `onRewind` and `onDispose`; never emit one-shot native triggers from compile/replay loops.
- Use only APIs listed by the current generated spec; never guess `pev.*` names. `pev.controls.set/get/clear`, `pev.camera.setDelta/clearDelta`, `pev.overlay.setBox/clearBox`, `pev.audio.spectrum`, `pev.decoration.setShader`, `pev.native.emitCompile/trigger`, `pev.chart.*`, `pev.clock`, `pev.log` are examples — confirm signatures/budgets before use.
- Scripts can use `pev.decoration.setShader(uid, bundlePath, shaderName, uniforms)` for an AssetBundle shader attached to an existing decoration; bundles belong inside the package (`assets/`).
- **No Studio script simulation exists:** LTS Studio/MCP has no `simulate_script` tool, no Node `vm` script-simulation tool and no opt-in environment variable (the historical `PEV_STUDIO_ALLOW_UNSAFE_SIMULATION` has no effect). Never attempt or request script simulation. Static `validate` only lints APIs; runtime script behavior and Jint timing must be verified by an in-game playtest.

## Native C# tier (`PEV.Contracts`)

Read `get_reference({topic:"native-contracts"})` / `docs/AI-EVENT-SPEC.md` for exact interfaces. Essentials:

- Implement `PEV.Contracts.Packages.IPevEventModule` (entryType = full type name). `Initialize(IPackageContext, ICoreServices)`; `CreateRuntime(IRuntimeSession)` returns `IEventRuntime` or null; optional `CreateEditorPreview`, `CreateInspectorWidget`; `Dispose`.
- Use `PEV.Contracts` only; avoid `Assembly-CSharp`/Harmony/Unity internals. External CLI builds may import `PEV.EventSDK.props` helpers; Studio `buildNative` currently references Contracts + Host (when installed) + UnityEngine DLLs but does not automatically import EventSDK helpers.
- Native runtimes must use `session.ResourceOwnerId` (or `editor.ResourceOwnerId`) for registrations, never raw `PackageId`.
- Lifecycle: `OnCompileChart`, `OnSessionStart`, `OnTrigger`, `OnFrameUpdate`, `OnLateUpdate`, `OnPauseChanged`, `OnRewind`, `Dispose`; reset effects on rewind/dispose; guard compile-only sessions (`IsCompileOnly`).
- Editor-only/export-only capabilities (`editor.*`, `export.*`) go in `capabilities.optional` and must be guarded with `core.HasCapability(...)`. For export read-only contexts, check `core.HasCapability("scope.export-only")` and skip live GPU/bundle initialization where appropriate.
- **Trust boundary:** native packages require the user to approve the DLL-set SHA-256 fingerprint. TrustGate is first-use SHA-256 TOFU, covers only `runtime/**/*.dll`, does not cover scripts/assets/manifest entry declarations/authors or the whole package, and the same DLL-set digest shares one approval. Revocation is persisted but takes full effect only on the next load/restart; already-loaded assemblies cannot be unloaded while the game runs. Once trusted, native code runs in-process with the user's privileges. Do not auto-approve, bypass trust UI or claim that revocation is an immediate kill switch.
- `buildNative:true` runs local `dotnet` on package C# sources. Only use for code the user authored/audited. Requires `ADOFAI_GAME_DIR` pointing to the game root and a net48-capable SDK. Package runtime must contain only the intended DLL under `runtime/`.
- Native family `showIf`/`hideIf` can use only fields listed in `core-rules.md` for that `nativeType`; PEV does not support universal escape from host type constraints.
- **Native field ownership boundary:** the host no longer force-hides `decorationImage`/`maskingTarget` on ordinary carriers, but custom renderers do not automatically implement every native field. Official BlackHole hides `blendMode/maskingType/maskingTarget`, Video hides `maskingType/maskingTarget/syncFloorDepth`, and NoiseField hides `blendMode` via `hideNative` because their custom renderers do not implement those native semantics. Disclose hidden fields; never claim all native fields are returned.

### Official native module resource limits (v3.0.0 LTS)

- **ColorGrading:** LUT single file ≤ **16 MiB**; LUT cache **8 entries / 12 MiB estimated**; **8 active layers per module**.
- **Video:** FFmpeg global concurrency **2**, queue **16**, queue wait **60 s**; cache **64 entries / 256 MiB**; RT per surface **≤ 8,294,400 pixels** (larger sources downscaled); global **8 RTs / 128 MiB estimated**; **16 video surfaces per session**; only `ffmpeg` resolved from trusted absolute entries of the system PATH.
- **NoiseField:** **12 depth layers globally**; **256 MiB estimated render-texture budget** process-wide.
- These caps are bounded best-effort budgets for the official modules and do not sandbox trusted third-party native code. `simulate_script` is not available; runtime behavior must be checked in game.

## Editor panels & graphs

PEV Studio's visual graph editor compiles to script and offers node-based control. `simulate_graph` previews camera/overlays deterministically without executing script; `compile_graph` reveals generated JS. Graph nodes are enumerated by `get_capabilities.nodes`; use `get_reference({topic:"studio-workflow"})` and `cookbook` for node patterns. Native inspector widgets (`IInspectorWidget`) are optional; simple events should rely on native ADOFAI parameters.
