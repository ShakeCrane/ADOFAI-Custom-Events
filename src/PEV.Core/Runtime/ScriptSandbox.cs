using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Jint;
using Jint.Native;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;
using PEV.Core;
using UnityEngine;
using UnityEngine.UI;

namespace PEV.Runtime
{
    /// <summary>
    /// Surface 7 (Light Tier): Hardened Jint JS sandbox exposing the safe, feature-agnostic subset
    /// of Surfaces 4-7 under global "pev". Zero trust prompt required; bounded memory/time/JSON.
    /// </summary>
    internal sealed class ScriptSandbox : IEventRuntime
    {
        private const int MaxMemoryBytes = ScriptProcessBudget.EngineMemoryBytes;
        private const uint MaxArraySize = 65536;
        private const int MaxStatementsPerCall = 200_000;
        private const int ColdStartBudgetMs = 400;
        private const int LifecycleBudgetMs = 150;
        private const int WarmupCallBudgetMs = 400;
        private const int FrameBudgetMs = 25;
        private const int MaxJsonBytes = 1024 * 1024;
        private const int MaxJsonDepth = 32;
        private const int MaxOverlayBoxes = 64;
        private const int MaxDecoQuads = 256;
        private const int MaxCompileEmits = 512;

        private const int MaxControlKeys = 128;
        private const int MaxKeyLength = 256;
        private const int MaxShaderKeys = 32;
        private const int MaxLiveEngines = 32;
        private static int _liveEngines;

        // Asset bundles live on the package, not on an individual preview or playthrough.
        private static readonly ConditionalWeakTable<IPackageContext, Dictionary<(string, string), Shader>>
            Shaders = new ConditionalWeakTable<IPackageContext, Dictionary<(string, string), Shader>>();

        private sealed class BudgetedTimeoutConstraint : Constraint
        {
            [DllImport("kernel32.dll")]
            private static extern IntPtr GetCurrentThread();
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit,
                out long kernel, out long user);

            private readonly Stopwatch _sw = new Stopwatch();
            private long _budgetTicks;
            private long _budgetCpuTicks;
            private int _budgetMs;
            private bool _useThreadCpu = Environment.OSVersion.Platform == PlatformID.Win32NT;
            private long _cpuStart;

            internal BudgetedTimeoutConstraint(int initialBudgetMs) => SetBudgetMs(initialBudgetMs);

            internal void SetBudgetMs(int ms)
            {
                _budgetMs = Math.Max(1, ms);
                _budgetTicks = (long)(Stopwatch.Frequency * (_budgetMs / 1000.0));
                _budgetCpuTicks = _budgetMs * 10000L; // GetThreadTimes uses 100ns units
            }

            public override bool IsAmortizable => true;

            public override void Reset()
            {
                _sw.Restart();
                if (_useThreadCpu)
                {
                    long now = ReadThreadCpuTicks();
                    if (now >= 0) _cpuStart = now;
                    else _useThreadCpu = false;
                }
            }

            public override void Check()
            {
                // Wall-clock starvation under scheduler contention must not kill a legitimate
                // script. On Windows measure current-thread CPU time (kernel+user) instead;
                // an infinite loop still accumulates CPU time and is isolated. Non-Windows
                // hosts keep the monotonic wall-clock fallback.
                long elapsed;
                if (_useThreadCpu)
                {
                    long now = ReadThreadCpuTicks();
                    if (now < 0) { _useThreadCpu = false; elapsed = _sw.ElapsedTicks; }
                    else elapsed = Math.Max(0, now - _cpuStart);
                    if (_useThreadCpu && elapsed > _budgetCpuTicks)
                        throw new TimeoutException($"script execution exceeded {_budgetMs}ms CPU budget");
                    if (_useThreadCpu) return;
                }
                else elapsed = _sw.ElapsedTicks;
                if (elapsed > _budgetTicks)
                    throw new TimeoutException($"script execution exceeded {_budgetMs}ms budget");
            }

            internal void CheckFinal()
            {
                // A single long-running statement (e.g. JSON.stringify) may not invoke a
                // Jint loop constraint at all. Re-check the full budget when the call
                // returns so an over-budget invocation is still isolated.
                if (_useThreadCpu)
                {
                    long now = ReadThreadCpuTicks();
                    if (now >= 0)
                    {
                        if (now - _cpuStart > _budgetCpuTicks)
                            throw new TimeoutException($"script execution exceeded {_budgetMs}ms CPU budget");
                        return;
                    }
                    _useThreadCpu = false;
                }
                if (_sw.ElapsedTicks > _budgetTicks)
                    throw new TimeoutException($"script execution exceeded {_budgetMs}ms budget");
            }

            internal static long ReadThreadCpuTicks()
            {
                try
                {
                    if (GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user))
                        return kernel + user;
                }
                catch { }
                return -1;
            }
        }

        private readonly bool _compileOnly;
        private readonly Dictionary<string, int> _controls = new Dictionary<string, int>(StringComparer.Ordinal);
        private int _controlBytes, _emits, _logBytes;
        private bool _leased, _compileRejected;
        private IChartCompiler _compiler;
        private readonly string _scopeOwnerId;
        private readonly string _scriptSource;
        private readonly IPackageContext _package;
        private readonly ICoreServices _core;

        private Engine _engine;
        private BudgetedTimeoutConstraint _timeoutConstraint;
        private ScriptProcessBudget.Account _cpuAccount;
        private IDisposable _cameraChannel;
        private readonly Dictionary<string, GameObject> _overlaySprites = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private readonly Dictionary<string, (GameObject Quad, Material Mat)> _decoQuads = new Dictionary<string, (GameObject, Material)>(StringComparer.Ordinal);
        private static Sprite _whiteSprite;
        private bool _warmedUp;
        private bool _faulted;
        private bool _disposed;

        internal bool IsFaulted => _faulted;
        internal string ScopeOwnerId => _scopeOwnerId;
        private bool Live => !_faulted && !_disposed && ResourceScopeRegistry.IsActive(_scopeOwnerId);
        private bool Writable => Live && !_compileOnly && _compiler == null;
        internal bool HasHandler(string name) => Live && HasFunction(name);

        internal ScriptSandbox(string packageId, string scriptSource, IPackageContext package, ICoreServices core,
            bool compileOnly = false)
        {
            _compileOnly = compileOnly;
            _scopeOwnerId = ResourceScopeRegistry.Issue(packageId, compileOnly ? "compile" : "sb");
            _scriptSource = scriptSource ?? "";
            _package = package;
            _core = core;
            try
            {
                if (_liveEngines >= MaxLiveEngines) throw new InvalidOperationException("script engine quota exceeded");
                // Process-wide aggregate memory reservation; throws (and the sandbox is isolated)
                // when other live engines already hold the whole aggregate budget.
                _cpuAccount = ScriptProcessBudget.Acquire(MaxMemoryBytes, compileOnly);
                ++_liveEngines;
                _leased = true;
                ResourceScopeRegistry.Track(_scopeOwnerId, this);
                BuildEngine(ColdStartBudgetMs);
            }
            catch (Exception e)
            {
                Trip("init", e);
            }
        }

        private void BuildEngine(int coldTimeoutMs)
        {
            _engine?.Dispose();
            _timeoutConstraint = new BudgetedTimeoutConstraint(coldTimeoutMs);
            _engine = new Engine(opts =>
            {
                opts.LimitMemory(MaxMemoryBytes);
                opts.MaxArraySize(MaxArraySize);
                opts.MaxStatements(MaxStatementsPerCall);
                opts.RegexTimeoutInterval(TimeSpan.FromMilliseconds(200));
                opts.LimitRecursion(64);
                opts.Strict(false);
                opts.Constraints.Constraints.Add(_timeoutConstraint);
            });
            // Jint exposes Atomics/SharedArrayBuffer; Atomics.wait blocks the host thread
            // without consuming CPU or reaching a loop constraint. PEV scripts have no
            // worker threads, so remove both blocking primitives from the sandbox.
            _engine.SetValue("Atomics", JsValue.Undefined);
            _engine.SetValue("SharedArrayBuffer", JsValue.Undefined);

            var host = new JsHostBridge(this);
            _engine.SetValue("__pevHost", host);
            _timeoutConstraint.SetBudgetMs(coldTimeoutMs);
            _engine.Constraints.Reset();
            long cpuStart = BudgetedTimeoutConstraint.ReadThreadCpuTicks();
            long wallStart = Stopwatch.GetTimestamp();
            _engine.Execute(BootstrapJs);
            _timeoutConstraint.SetBudgetMs(coldTimeoutMs);
            _engine.Constraints.Reset();
            _engine.Execute(_scriptSource);
            ChargeAggregateCpu(cpuStart, wallStart);
        }

        public void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances)
        {
            if (!Live || compiler == null || !HasFunction("onCompile")) return;
            using var batch = HostRuntimeGateway.Runtime.BeginChartCompilerBatch(compiler);
            _compiler = batch ?? compiler;
            _emits = 0;
            _compileRejected = false;
            try
            {
                InvokeJs("onCompile", LifecycleBudgetMs, SerializeInstances(instances));
                if (Live && !_compileRejected) batch?.Commit();
            }
            catch (Exception e) { Trip("onCompile", e); }
            finally { _compiler = null; }
        }

        public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances)
        {
            if (!Live || !HasFunction("onStart")) return;
            try { InvokeJs("onStart", LifecycleBudgetMs, SerializeInstances(instances)); }
            catch (Exception e) { Trip("onStart", e); }
        }

        public void OnTrigger(IParamSnapshot instance, TriggerContext ctx)
        {
            if (!Live || !HasFunction("onTrigger")) return;
            try
            {
                string instJson = SerializeInstance(instance);
                string ctxJson = JsonConvert.SerializeObject(new
                {
                    floor = ctx.Floor,
                    songPosition = SafeNum(ctx.SongPositionSeconds),
                    triggerTime = SafeNum(ctx.TriggerTimeSeconds),
                    beat = SafeNum(ctx.Beat),
                    bpm = SafeNum(ctx.EffectiveBpm),
                    pitch = SafeNum(ctx.EffectivePitch),
                    isStartReplay = ctx.IsStartReplay
                });
                InvokeJs("onTrigger", FrameBudgetMs, instJson, ctxJson);
            }
            catch (Exception e) { Trip("onTrigger", e); }
        }

        public void OnFrameUpdate(FrameContext ctx)
        {
            if (!Live || !HasFunction("onUpdate")) return;
            try
            {
                string ctxJson = JsonConvert.SerializeObject(new
                {
                    songPosition = SafeNum(ctx.SongPositionSeconds),
                    dspTime = SafeNum(ctx.DspTime),
                    beat = SafeNum(ctx.Beat),
                    deltaTime = SafeNum(ctx.DeltaTime),
                    unscaledDeltaTime = SafeNum(ctx.UnscaledDeltaTime),
                    floor = ctx.CurrentFloor,
                    bpm = SafeNum(ctx.EffectiveBpm),
                    pitch = SafeNum(ctx.EffectivePitch),
                    paused = ctx.IsPaused
                });
                InvokeJs("onUpdate", FrameBudgetMs, ctxJson);
            }
            catch (Exception e) { Trip("onUpdate", e); }
        }

        public void OnLateUpdate(FrameContext ctx)
        {
            if (!Live || !HasFunction("onLateUpdate")) return;
            try
            {
                string ctxJson = JsonConvert.SerializeObject(new
                {
                    songPosition = SafeNum(ctx.SongPositionSeconds),
                    beat = SafeNum(ctx.Beat),
                    deltaTime = SafeNum(ctx.DeltaTime),
                    floor = ctx.CurrentFloor,
                    bpm = SafeNum(ctx.EffectiveBpm),
                    pitch = SafeNum(ctx.EffectivePitch),
                    paused = ctx.IsPaused
                });
                InvokeJs("onLateUpdate", FrameBudgetMs, ctxJson);
            }
            catch (Exception e) { Trip("onLateUpdate", e); }
        }

        public void OnPauseChanged(bool paused)
        {
            if (!Live || !HasFunction("onPause")) return;
            try { InvokeJs("onPause", FrameBudgetMs, paused ? "true" : "false"); }
            catch (Exception e) { Trip("onPause", e); }
        }

        public void OnRewind(RewindContext ctx)
        {
            if (!Live) return;
            ClearVisualResources();
            if (HasFunction("onRewind"))
            {
                try { InvokeJs("onRewind", FrameBudgetMs, JsonConvert.SerializeObject(new { floor = ctx.TargetFloor, isRestart = ctx.IsRestart, reason = ctx.Reason.ToString() })); }
                catch (Exception e) { Trip("onRewind", e); }
            }
        }

        internal void RunEditorPreview(IReadOnlyList<IParamSnapshot> instances, float dt)
        {
            if (!Live || !HasFunction("onEditorPreview")) return;
            try { InvokeJs("onEditorPreview", FrameBudgetMs, SerializeInstances(instances), SafeNum(dt).ToString(CultureInfo.InvariantCulture)); }
            catch (Exception e) { Trip("onEditorPreview", e); }
        }

        public void Dispose()
        {
            if (_disposed || !ResourceScopeRegistry.IsMainThread) return;
            _disposed = true;
            try
            {
                if (!_faulted && HasFunction("onDispose"))
                    InvokeJs("onDispose", FrameBudgetMs);
            }
            catch { }
            finally
            {
                if (ResourceScopeRegistry.IsActive(_scopeOwnerId)) ResourceScopeRegistry.CleanupOwner(_scopeOwnerId);
                if (_leased) { _leased = false; --_liveEngines; ScriptProcessBudget.Release(_cpuAccount); _cpuAccount = null; }
                try { ClearVisualResources(); }
                finally { _engine?.Dispose(); _engine = null; }
            }
        }

        private void ClearVisualResources()
        {
            _cameraChannel?.Dispose();
            _cameraChannel = null;
            ClearControls();
            HostRuntimeGateway.Runtime.ClearOverlayOwner(_scopeOwnerId);
            _overlaySprites.Clear();

            foreach (var item in _decoQuads.Values)
            {
                if (item.Quad != null) UnityEngine.Object.Destroy(item.Quad);
                if (item.Mat != null) UnityEngine.Object.Destroy(item.Mat);
            }
            _decoQuads.Clear();
        }

        private bool HasFunction(string name)
        {
            if (_engine == null || _faulted) return false;
            try
            {
                var val = _engine.GetValue(name);
                return val != null && !val.IsUndefined() && !val.IsNull() && val.IsCallable();
            }
            catch { return false; }
        }

        private void InvokeJs(string fnName, int budgetMs, params string[] jsonArgs)
        {
            if (_engine == null || _faulted) return;
            int effectiveBudget = !_warmedUp && budgetMs < WarmupCallBudgetMs ? WarmupCallBudgetMs : budgetMs;
            _timeoutConstraint.SetBudgetMs(effectiveBudget);
            _engine.Constraints.Reset();
            var fn = _engine.GetValue("__pevInvoke");
            var args = new JsValue[jsonArgs.Length + 1];
            args[0] = fnName;
            for (int i = 0; i < jsonArgs.Length; i++) args[i + 1] = jsonArgs[i] ?? "null";
            long cpuStart = BudgetedTimeoutConstraint.ReadThreadCpuTicks();
            long wallStart = Stopwatch.GetTimestamp();
            _engine.Invoke(fn, args);
            _timeoutConstraint.CheckFinal();
            _warmedUp = true;
            ChargeAggregateCpu(cpuStart, wallStart);
        }

        private void ChargeAggregateCpu(long cpuStartTicks, long wallStartTicks)
        {
            // Windows measures thread CPU time (same clock as the per-call budget); other hosts
            // fall back to the monotonic wall clock. Scripts run on the main thread, so the
            // current-thread delta is the CPU this invocation actually consumed.
            double elapsedMs;
            long cpuNow = cpuStartTicks >= 0 ? BudgetedTimeoutConstraint.ReadThreadCpuTicks() : -1;
            if (cpuStartTicks >= 0 && cpuNow >= cpuStartTicks)
                elapsedMs = (cpuNow - cpuStartTicks) / 10000.0; // GetThreadTimes uses 100ns units
            else
                elapsedMs = Math.Max(0, Stopwatch.GetTimestamp() - wallStartTicks) * 1000.0 / Stopwatch.Frequency;
            ScriptProcessBudget.Record(_cpuAccount, elapsedMs);
        }

        private void Trip(string stage, Exception e)
        {
            _faulted = true;
            try { Dispose(); } catch { }
            try { _package.Log.Error($"script faulted in {stage}; isolated", e); } catch { }
        }

        // ---- Host Bridge Methods Invoked from JS ----

        private void ClearControls()
        {
            _core.Controls.ClearOwner(_scopeOwnerId);
            _controls.Clear();
            _controlBytes = 0;
        }

        private static bool Key(string key) => !string.IsNullOrEmpty(key) && key.Length <= MaxKeyLength;

        internal sealed class JsHostBridge
        {
            private readonly ScriptSandbox _owner;
            internal JsHostBridge(ScriptSandbox owner) { _owner = owner; }

            public void log(string msg)
            {
                if (!_owner.Live || msg == null || msg.Length > 4096 || _owner._logBytes >= MaxJsonBytes) return;
                _owner._logBytes += Encoding.UTF8.GetByteCount(msg) + 1;
                _owner._package.Log.Info(msg);
            }

            public string getClock()
            {
                var c = _owner._core.Game.Clock;
                return JsonConvert.SerializeObject(new
                {
                    songPosition = SafeNum(c.SongPositionSeconds),
                    visualPosition = SafeNum(c.VisualSongPositionSeconds),
                    dspTime = SafeNum(c.DspTime),
                    beat = SafeNum(c.Beat),
                    bpm = SafeNum(c.CurrentBpm),
                    pitch = SafeNum(c.EffectivePitch),
                    started = c.HasSongStarted,
                    paused = c.IsPaused
                });
            }

            public string getChartInfo()
            {
                var ch = _owner._core.Game.Chart;
                return JsonConvert.SerializeObject(new
                {
                    tileCount = ch.TileCount,
                    baseBpm = SafeNum(ch.BaseBpm),
                    songOffsetMs = SafeNum(ch.SongOffsetMs)
                });
            }

            public double floorToSeconds(int floor) => SafeNum(_owner._core.Game.Chart.FloorToSeconds(floor));
            public double beatsToSeconds(double beats, int refFloor) => SafeNum(_owner._core.Game.Chart.BeatsToSeconds(beats, refFloor));
            public double secondsToBeats(double seconds, int refFloor) => SafeNum(_owner._core.Game.Chart.SecondsToBeats(seconds, refFloor));
            public int resolveTargetFloor(int sourceFloor, string rel, int offset) => _owner._core.Game.Chart.ResolveTargetFloor(sourceFloor, rel, offset);

            public string getTile(int floor)
            {
                if (!_owner._core.Game.Chart.TryGetTile(floor, out var t)) return "null";
                return JsonConvert.SerializeObject(new
                {
                    floor = t.Floor,
                    x = SafeNum(t.Position.x),
                    y = SafeNum(t.Position.y),
                    bpm = SafeNum(t.Bpm),
                    time = SafeNum(t.TimeSeconds),
                    midspin = t.IsMidspin,
                    reversed = t.IsReversed
                });
            }

            public void setCameraDelta(double dx, double dy, double rotDeg, double zoomMul)
            {
                if (!_owner.Writable) return;
                if (_owner._cameraChannel == null)
                    _owner._cameraChannel = _owner._core.CameraArbitrator.AcquireAdditiveChannel(_owner._scopeOwnerId);
                _owner._core.CameraArbitrator.SetAdditiveDelta(_owner._cameraChannel, new CameraTransformDelta
                {
                    PositionOffset = new Vector2((float)SafeNum(dx), (float)SafeNum(dy)),
                    RotationOffsetDegrees = (float)SafeNum(rotDeg),
                    ZoomMultiplier = zoomMul > 0.05 && zoomMul < 20 ? (float)zoomMul : 1f
                });
            }

            public void clearCameraDelta()
            {
                if (!_owner.Writable) return;
                _owner._cameraChannel?.Dispose();
                _owner._cameraChannel = null;
            }

            public bool triggerNative(string eventType, int floor, string propsJson)
            {
                if (!_owner.Writable || floor < 0 || !Key(eventType)) return false;
                var props = ParseShallowDict(propsJson);
                return props != null && _owner._core.Game.Mutator.TriggerNativeEvent(eventType, floor, props);
            }

            public bool emitCompile(int floor, string eventType, string propsJson)
            {
                var compiler = _owner._compiler;
                if (!_owner.Live || compiler == null || _owner._compileRejected) return false;
                string error = "invalid native action or compile limit exceeded";
                if (++_owner._emits <= MaxCompileEmits && floor >= 0 && Key(eventType) &&
                    ParseShallowDict(propsJson) is { } props && compiler.EmitNativeEvent(floor, eventType, props, out error))
                    return true;
                _owner._compileRejected = true;
                try { _owner._package.Log.Warn("compile batch rejected: " + error); } catch { }
                return false;
            }

            public void setOverlayBox(string key, string optsJson)
            {
                if (!_owner.Writable || !Key(key)) return;
                var obj = ParseSafeObject(optsJson);
                if (obj == null) return;

                if (!_owner._overlaySprites.TryGetValue(key, out var go) || go == null)
                {
                    if (_owner._overlaySprites.Count >= MaxOverlayBoxes) return;
                    go = _owner._core.Overlays.CreateOverlayRoot(_owner._scopeOwnerId, "Overlay_" + key, 100);
                    var img = go.AddComponent<Image>();
                    img.sprite = GetWhiteSprite();
                    img.raycastTarget = false;
                    _owner._overlaySprites[key] = go;
                }

                var image = go.GetComponent<Image>();
                var rt = go.GetComponent<RectTransform>();
                float x = obj.Value<float?>("x") ?? 0.5f;
                float y = obj.Value<float?>("y") ?? 0.5f;
                float w = obj.Value<float?>("width") ?? 1f;
                float h = obj.Value<float?>("height") ?? 1f;
                float alpha = Mathf.Clamp01(obj.Value<float?>("alpha") ?? 1f);
                string hex = obj.Value<string>("color") ?? "#FFFFFF";
                if (!ColorUtility.TryParseHtmlString(hex.StartsWith("#") ? hex : "#" + hex, out var col))
                    col = Color.white;
                col.a = alpha;
                image.color = col;

                rt.anchorMin = new Vector2(x - w * 0.5f, y - h * 0.5f);
                rt.anchorMax = new Vector2(x + w * 0.5f, y + h * 0.5f);
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                go.SetActive(alpha > 0.0005f && w > 0f && h > 0f);
            }

            public void clearOverlayBox(string key)
            {
                if (!_owner.Writable || !Key(key)) return;
                if (_owner._overlaySprites.TryGetValue(key, out var go))
                {
                    if (go != null) UnityEngine.Object.Destroy(go);
                    _owner._overlaySprites.Remove(key);
                }
            }

            public void setDecorationShader(string uid, string bundlePath, string shaderName, string uniformsJson)
            {
                if (!_owner.Writable || !Key(uid) || !Key(bundlePath) || !Key(shaderName)) return;
                if (!_owner._decoQuads.TryGetValue(uid, out var entry) && _owner._decoQuads.Count >= MaxDecoQuads) return;
                var uniforms = ParseSafeObject(uniformsJson);
                if (uniforms == null || uniforms.Count > 128 ||
                    !_owner._core.DecorationVisuals.TryGetVisual(new EventUid(uid), out var handle) || handle.Transform == null)
                    return;

                var cache = Shaders.GetOrCreateValue(_owner._package);
                var shaderKey = (bundlePath, shaderName);
                if (!cache.TryGetValue(shaderKey, out var shader))
                {
                    if (cache.Count >= MaxShaderKeys) return;
                    cache.Add(shaderKey, null); // failed loads also consume a slot
                    var bundle = _owner._package.Assets.LoadAssetBundle(bundlePath);
                    if (bundle != null) cache[shaderKey] = shader = bundle.LoadAsset<Shader>(shaderName);
                }
                if (shader == null) return;
                if (entry.Quad == null || entry.Mat == null || entry.Mat.shader != shader)
                {
                    if (entry.Quad != null) UnityEngine.Object.Destroy(entry.Quad);
                    if (entry.Mat != null) UnityEngine.Object.Destroy(entry.Mat);

                    var quad = CreatePureQuad("PEV.ShaderQuad." + uid);
                    var mat = new Material(shader);
                    var mr = quad.GetComponent<MeshRenderer>();
                    mr.sharedMaterial = mat;
                    entry = (quad, mat);
                    _owner._decoQuads[uid] = entry;
                }

                entry.Quad.transform.SetParent(handle.Transform, worldPositionStays: false);
                entry.Quad.transform.localPosition = Vector3.zero;
                entry.Quad.transform.localRotation = Quaternion.identity;
                entry.Quad.transform.localScale = handle.IsVisible ? Vector3.one : Vector3.zero;
                entry.Quad.SetActive(handle.IsVisible);

                var mr2 = entry.Quad.GetComponent<MeshRenderer>();
                if (mr2 != null)
                {
                    mr2.sortingLayerID = handle.SortingLayerId;
                    mr2.sortingOrder = handle.SortingOrder;
                }

                ApplyUniforms(entry.Mat, uniforms);
            }

            public void clearDecorationShader(string uid)
            {
                if (!_owner.Writable || !Key(uid)) return;
                if (_owner._decoQuads.TryGetValue(uid, out var entry))
                {
                    if (entry.Quad != null) UnityEngine.Object.Destroy(entry.Quad);
                    if (entry.Mat != null) UnityEngine.Object.Destroy(entry.Mat);
                    _owner._decoQuads.Remove(uid);
                }
            }

            public string projectDecorationViewport(string uid)
            {
                if (!_owner._core.DecorationVisuals.TryProjectViewportRect(new EventUid(uid), null, out var rect))
                    return "null";
                return JsonConvert.SerializeObject(new
                {
                    x = SafeNum(rect.x),
                    y = SafeNum(rect.y),
                    width = SafeNum(rect.width),
                    height = SafeNum(rect.height),
                    centerX = SafeNum(rect.center.x),
                    centerY = SafeNum(rect.center.y)
                });
            }

            public string getAudioSpectrum(int bins)
            {
                int size = 64;
                if (bins >= 128) size = 128;
                if (bins >= 256) size = 256;
                if (bins >= 512) size = 512;
                var buf = new float[size];
                _owner._core.Audio.GetSongSpectrum(buf);
                return JsonConvert.SerializeObject(buf);
            }

            public bool setControl(string key, string valueJson, int priority)
            {
                if (!_owner.Writable || !Key(key) || string.IsNullOrEmpty(valueJson) || valueJson.Length > MaxJsonBytes) return false;
                if (!_owner._controls.TryGetValue(key, out var old) && _owner._controls.Count >= MaxControlKeys) return false;
                int bytes = Encoding.UTF8.GetByteCount(key) + Encoding.UTF8.GetByteCount(valueJson);
                int next = _owner._controlBytes - old + bytes;
                if (next > MaxJsonBytes || ParseJson(valueJson) is not { } token) return false;
                var val = Storage.EventInstanceData.Unwrap(token);
                HostRuntimeGateway.Runtime.SetOrReplaceControlOverride(_owner._scopeOwnerId, key, val, priority);
                _owner._controls[key] = bytes;
                _owner._controlBytes = next;
                return true;
            }

            public string getControl(string key)
            {
                if (!_owner.Live || !Key(key) || !_owner._core.Controls.TryGetEffective(key, out var val))
                    return "null";
                return JsonConvert.SerializeObject(val);
            }

            public void clearControls() { if (_owner.Writable) _owner.ClearControls(); }
        }

        private static void ApplyUniforms(Material mat, JObject uniforms)
        {
            foreach (var prop in uniforms.Properties())
            {
                string key = prop.Name;
                if (!Key(key) || !mat.HasProperty(key)) continue;
                var val = prop.Value;
                if (val.Type == JTokenType.Float || val.Type == JTokenType.Integer)
                {
                    float f = val.Value<float>();
                    if (!float.IsNaN(f) && !float.IsInfinity(f)) mat.SetFloat(key, f);
                }
                else if (val.Type == JTokenType.String)
                {
                    string s = val.Value<string>();
                    if (!string.IsNullOrEmpty(s) && ColorUtility.TryParseHtmlString(s.StartsWith("#") ? s : "#" + s, out var col))
                        mat.SetColor(key, col);
                }
                else if (val is JArray arr && arr.Count >= 2)
                {
                    float x = arr[0].Value<float>();
                    float y = arr[1].Value<float>();
                    float z = arr.Count > 2 ? arr[2].Value<float>() : 0f;
                    float w = arr.Count > 3 ? arr[3].Value<float>() : 0f;
                    mat.SetVector(key, new Vector4(x, y, z, w));
                }
            }
        }

        private static Mesh _unitQuadMesh;
        private static GameObject CreatePureQuad(string name)
        {
            if (_unitQuadMesh == null)
            {
                _unitQuadMesh = new Mesh { name = "PEV.UnitQuad" };
                _unitQuadMesh.vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f),
                    new Vector3( 0.5f, -0.5f, 0f),
                    new Vector3(-0.5f,  0.5f, 0f),
                    new Vector3( 0.5f,  0.5f, 0f)
                };
                _unitQuadMesh.uv = new[]
                {
                    new Vector2(0f, 0f), new Vector2(1f, 0f),
                    new Vector2(0f, 1f), new Vector2(1f, 1f)
                };
                _unitQuadMesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
                _unitQuadMesh.RecalculateBounds();
            }
            var go = new GameObject(name);
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = _unitQuadMesh;
            go.AddComponent<MeshRenderer>();
            return go;
        }

        private static Sprite GetWhiteSprite()
        {
            if (_whiteSprite != null) return _whiteSprite;
            var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.SetPixel(0, 0, Color.white);
            tex.Apply();
            _whiteSprite = Sprite.Create(tex, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f));
            return _whiteSprite;
        }

        private static string SerializeInstances(IReadOnlyList<IParamSnapshot> instances)
        {
            var list = new List<object>(instances?.Count ?? 0);
            if (instances != null)
            {
                foreach (var inst in instances)
                    list.Add(ToPlainObject(inst));
            }
            return JsonConvert.SerializeObject(list);
        }

        private static string SerializeInstance(IParamSnapshot inst) =>
            JsonConvert.SerializeObject(ToPlainObject(inst));

        private static object ToPlainObject(IParamSnapshot inst)
        {
            if (inst == null) return null;
            return new
            {
                uid = inst.Uid.Value,
                id = inst.EventId,
                kind = inst.Kind == EventKind.Decoration ? "decoration" : "action",
                floor = inst.Floor,
                enabled = inst.Enabled,
                tag = inst.Tag,
                @params = inst.Raw
            };
        }

        private static JToken ParseJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > MaxJsonBytes || Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
                return null;
            try
            {
                using var sr = new System.IO.StringReader(json);
                using var jr = new JsonTextReader(sr) { MaxDepth = MaxJsonDepth, DateParseHandling = DateParseHandling.None };
                var token = JToken.ReadFrom(jr, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                return jr.Read() ? null : token;
            }
            catch { return null; }
        }

        private static JObject ParseSafeObject(string json) => ParseJson(json) as JObject;

        private static Dictionary<string, object> ParseShallowDict(string json)
        {
            var obj = ParseSafeObject(json);
            if (obj == null || obj.Count > 32) return null;
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var p in obj.Properties())
                dict[p.Name] = Storage.EventInstanceData.Unwrap(p.Value);
            return dict;
        }

        private static double SafeNum(double v) => double.IsNaN(v) || double.IsInfinity(v) ? 0.0 : v;

        private const string BootstrapJs = @"
var pev = (function(h) {
  function parse(s) { return s && s !== 'null' ? JSON.parse(s) : null; }
  function tile(f) { return typeof f === 'number' && f >= 0 && f === (f | 0) ? f : -1; }
  function properties(p) { try { return p === undefined ? '{}' : JSON.stringify(p) || ''; } catch (_) { return ''; } }
  return {
    log: function(m) { h.log(String(m)); },
    clock: function() { return parse(h.getClock()); },
    chart: {
      info: function() { return parse(h.getChartInfo()); },
      floorToSeconds: function(f) { return h.floorToSeconds(f | 0); },
      beatsToSeconds: function(b, f) { return h.beatsToSeconds(Number(b) || 0, f | 0); },
      secondsToBeats: function(s, f) { return h.secondsToBeats(Number(s) || 0, f | 0); },
      resolveTargetFloor: function(src, rel, off) { return h.resolveTargetFloor(src | 0, String(rel || 'ThisTile'), off | 0); },
      getTile: function(f) { return parse(h.getTile(f | 0)); }
    },
    camera: {
      setDelta: function(dx, dy, rot, zoom) { h.setCameraDelta(Number(dx) || 0, Number(dy) || 0, Number(rot) || 0, zoom == null ? 1 : Number(zoom)); },
      clearDelta: function() { h.clearCameraDelta(); }
    },
    native: {
      trigger: function(type, floor, props) { return h.triggerNative(String(type), tile(floor), properties(props)); },
      emitCompile: function(floor, type, props) { return h.emitCompile(tile(floor), String(type), properties(props)); }
    },
    overlay: {
      setBox: function(key, opts) { h.setOverlayBox(String(key), JSON.stringify(opts || {})); },
      clearBox: function(key) { h.clearOverlayBox(String(key)); }
    },
    decoration: {
      setShader: function(uid, bundlePath, shaderName, uniforms) { h.setDecorationShader(String(uid), String(bundlePath), String(shaderName), JSON.stringify(uniforms || {})); },
      clearShader: function(uid) { h.clearDecorationShader(String(uid)); },
      projectViewport: function(uid) { return parse(h.projectDecorationViewport(String(uid))); }
    },
    audio: {
      spectrum: function(bins) { return parse(h.getAudioSpectrum(bins | 0)); }
    },
    controls: {
      set: function(key, val, priority) { return h.setControl(String(key), JSON.stringify(val), priority | 0); },
      get: function(key) { return parse(h.getControl(String(key))); },
      clear: function() { h.clearControls(); }
    }
  };
})(__pevHost);
delete this.__pevHost;
function __pevInvoke(name) {
  var fn = this[name];
  if (typeof fn !== 'function') return;
  var args = [];
  for (var i = 1; i < arguments.length; i++) {
    var raw = arguments[i];
    args.push(raw && raw !== 'null' ? JSON.parse(raw) : null);
  }
    return fn.apply(null, args);
}
";
    }

    /// <summary>
    /// Process-wide script budgets shared by every live ScriptSandbox. Per-engine limits
    /// (Jint memory cap and per-call thread-CPU timeout) cannot stop a chart that stacks many
    /// script events, so the aggregate ceiling is enforced here:
    ///  * Memory: each leased engine reserves <see cref="EngineMemoryBytes"/> of the process
    ///    budget. When a new reservation would exceed the aggregate ceiling the sandbox is
    ///    faulted/isolated during initialization before any engine is built.
    ///  * CPU: CPU spent inside script invocations is booked per engine over a rolling window.
    ///    Once aggregate window usage exceeds the budget, an engine whose own usage is above
    ///    its fair share is isolated; light peers are left running. Disposing (or tripping) an
    ///    engine drops its samples and reservation, so the remaining packages recover.
    /// </summary>
    internal static class ScriptProcessBudget
    {
        internal const int EngineMemoryBytes = 32 * 1024 * 1024;
        internal const long AggregateMemoryBudgetBytes = 256L * 1024 * 1024; // 8 engines at the per-engine cap
        internal const int AggregateCpuWindowMs = 5000;
        internal const double AggregateCpuBudgetMs = 2000.0; // 400ms CPU/s sustained across all scripts

        internal sealed class Account
        {
            internal readonly int ReservedBytes;
            internal readonly bool IsCompileHeadroom;
            internal readonly Queue<(long Ticks, double Ms)> Samples = new Queue<(long Ticks, double Ms)>();

            internal Account(int reservedBytes, bool isCompileHeadroom)
            {
                ReservedBytes = reservedBytes;
                IsCompileHeadroom = isCompileHeadroom;
            }
        }

        private static readonly object Sync = new object();
        private static readonly HashSet<Account> Accounts = new HashSet<Account>();
        private static long _reservedMemoryBytes;
        private static int _compileHeadroomEngines;
        private static long _memoryBudgetBytes = AggregateMemoryBudgetBytes;
        private static double _cpuBudgetMs = AggregateCpuBudgetMs;
        private static int _cpuWindowMs = AggregateCpuWindowMs;

        internal static int LiveEngines { get { lock (Sync) return Accounts.Count; } }
        internal static long ReservedMemoryBytes { get { lock (Sync) return _reservedMemoryBytes; } }
        internal static long MemoryBudgetBytes { get { lock (Sync) return _memoryBudgetBytes; } }

        internal static Account Acquire(int memoryBytes, bool compileOnly = false)
        {
            if (memoryBytes < 0) throw new ArgumentOutOfRangeException(nameof(memoryBytes));
            lock (Sync)
            {
                long next = _reservedMemoryBytes + memoryBytes;
                bool isCompileHeadroom = false;
                if (next > _memoryBudgetBytes)
                {
                    if (compileOnly && _compileHeadroomEngines == 0 && next <= _memoryBudgetBytes + EngineMemoryBytes)
                    {
                        isCompileHeadroom = true;
                        _compileHeadroomEngines++;
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            $"script aggregate memory budget exceeded: reserving {memoryBytes} bytes with {_reservedMemoryBytes} already reserved exceeds {_memoryBudgetBytes} bytes across {Accounts.Count} live engines");
                    }
                }
                _reservedMemoryBytes = next;
                var account = new Account(memoryBytes, isCompileHeadroom);
                Accounts.Add(account);
                return account;
            }
        }

        internal static void Release(Account account)
        {
            if (account == null) return;
            lock (Sync)
            {
                if (Accounts.Remove(account))
                {
                    _reservedMemoryBytes = Math.Max(0, _reservedMemoryBytes - account.ReservedBytes);
                    if (account.IsCompileHeadroom)
                        _compileHeadroomEngines = Math.Max(0, _compileHeadroomEngines - 1);
                }
            }
        }

        internal static void Record(Account account, double cpuMs)
        {
            if (account == null || cpuMs < 0 || double.IsNaN(cpuMs)) return;
            lock (Sync)
            {
                if (!Accounts.Contains(account)) return;
                long now = Stopwatch.GetTimestamp();
                long windowTicks = (long)(Stopwatch.Frequency * (_cpuWindowMs / 1000.0));
                account.Samples.Enqueue((now, cpuMs));
                double total = 0;
                foreach (var peer in Accounts)
                {
                    while (peer.Samples.Count > 0 && now - peer.Samples.Peek().Ticks > windowTicks)
                        peer.Samples.Dequeue();
                    foreach (var sample in peer.Samples) total += sample.Ms;
                }
                if (total <= _cpuBudgetMs) return;
                double mine = 0;
                foreach (var sample in account.Samples) mine += sample.Ms;
                double fairShare = _cpuBudgetMs / Math.Max(1, Accounts.Count);
                if (mine > fairShare)
                    throw new TimeoutException(
                        $"script execution exceeded process aggregate CPU budget: {total:0.0}ms across {Accounts.Count} engines in {_cpuWindowMs}ms exceeds {_cpuBudgetMs:0.0}ms (caller used {mine:0.0}ms, fair share {fairShare:0.0}ms)");
            }
        }

        // Test hooks: the production constants above are never lowered at runtime.
        internal static void ConfigureForTests(long? memoryBudgetBytes = null, double? cpuBudgetMs = null, int? cpuWindowMs = null)
        {
            lock (Sync)
            {
                _memoryBudgetBytes = memoryBudgetBytes ?? AggregateMemoryBudgetBytes;
                _cpuBudgetMs = cpuBudgetMs ?? AggregateCpuBudgetMs;
                _cpuWindowMs = cpuWindowMs ?? AggregateCpuWindowMs;
            }
        }

        internal static void ResetForTests()
        {
            lock (Sync)
            {
                Accounts.Clear();
                _reservedMemoryBytes = 0;
                _compileHeadroomEngines = 0;
                _memoryBudgetBytes = AggregateMemoryBudgetBytes;
                _cpuBudgetMs = AggregateCpuBudgetMs;
                _cpuWindowMs = AggregateCpuWindowMs;
            }
        }
    }
}
