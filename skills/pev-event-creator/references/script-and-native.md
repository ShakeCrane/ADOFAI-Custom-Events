# Script and Native Reference

## JavaScript tier (`pev.*`)

Read the generated `script-api` reference from MCP `get_reference({topic:"script-api"})` or `docs/AI-EVENT-SPEC.md` before using any API. Key rules:

- Script runs in an isolated Jint sandbox per phase (compile, playback, editor preview) with unique `ResourceOwnerId`; 32 MiB per engine, bounded statements/time, no CLR access.
- Lifecycle callbacks: `onCompile(instances)`, `onStart(instances)`, `onTrigger(instance, ctx)`, `onUpdate(ctx)`, `onLateUpdate(ctx)`, `onPause(paused)`, `onRewind(ctx)`, `onDispose()`, optional `onEditorPreview(instances, dt)`.
- Use `ctx.isStartReplay` guards on one-shot effects; reset all visuals/controls/audio in `onRewind` and `onDispose`; never emit one-shot native triggers from compile/replay loops.
- Use only APIs listed by the current generated spec; never guess `pev.*` names. `pev.controls.set/get/clear`, `pev.camera.setDelta/clearDelta`, `pev.overlay.setBox/clearBox`, `pev.audio.spectrum`, `pev.decoration.setShader`, `pev.native.emitCompile/trigger`, `pev.chart.*`, `pev.clock`, `pev.log` are examples — confirm signatures/budgets before use.
- Scripts can use `pev.decoration.setShader(uid, bundlePath, shaderName, uniforms)` for an AssetBundle shader attached to an existing decoration; bundles belong inside the package (`assets/`).
- Never try to access Node/CLR/file system or escape the sandbox. Do not treat `simulate_script` opt-in as a sandbox guarantee.

## Native C# tier (`PEV.Contracts`)

Read `get_reference({topic:"native-contracts"})` / `docs/AI-EVENT-SPEC.md` for exact interfaces. Essentials:

- Implement `PEV.Contracts.Packages.IPevEventModule` (entryType = full type name). `Initialize(IPackageContext, ICoreServices)`; `CreateRuntime(IRuntimeSession)` returns `IEventRuntime` or null; optional `CreateEditorPreview`, `CreateInspectorWidget`; `Dispose`.
- Use `PEV.Contracts` only; avoid `Assembly-CSharp`/Harmony/Unity internals. External CLI builds may import `PEV.EventSDK.props` helpers; Studio `buildNative` currently references Contracts + Host (when installed) + UnityEngine DLLs but does not automatically import EventSDK helpers.
- Native runtimes must use `session.ResourceOwnerId` (or `editor.ResourceOwnerId`) for registrations, never raw `PackageId`.
- Lifecycle: `OnCompileChart`, `OnSessionStart`, `OnTrigger`, `OnFrameUpdate`, `OnLateUpdate`, `OnPauseChanged`, `OnRewind`, `Dispose`; reset effects on rewind/dispose; guard compile-only sessions (`IsCompileOnly`).
- Editor-only/export-only capabilities (`editor.*`, `export.*`) go in `capabilities.optional` and must be guarded with `core.HasCapability(...)`. For export read-only contexts, check `core.HasCapability("scope.export-only")` and skip live GPU/bundle initialization where appropriate.
- Trust: native packages require the user to approve the DLL-set SHA-256 fingerprint; trust is TOFU, covers only `runtime/**/*.dll`, does not cover scripts/assets/entry declarations, and revocation is not an immediate unload. Do not auto-approve or bypass trust UI.
- `buildNative:true` runs local `dotnet` on package C# sources. Only use for code the user authored/audited. Requires `ADOFAI_GAME_DIR` pointing to the game root and a net48-capable SDK. Package runtime must contain only the intended DLL under `runtime/`.
- Native family `showIf`/`hideIf` can use only fields listed in `core-rules.md` for that `nativeType`; PEV does not support universal escape from host type constraints.

## Editor panels & graphs

PEV Studio's visual graph editor compiles to script and offers node-based control. `simulate_graph` previews camera/overlays deterministically without executing script; `compile_graph` reveals generated JS. Graph nodes are enumerated by `get_capabilities.nodes`; use `get_reference({topic:"studio-workflow"})` and `cookbook` for node patterns. Native inspector widgets (`IInspectorWidget`) are optional; simple events should rely on native ADOFAI parameters.
