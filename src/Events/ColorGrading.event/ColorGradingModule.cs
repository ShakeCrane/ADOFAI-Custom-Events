using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;
using PEV.EventSDK.Color;
using PEV.EventSDK.UI;
using UnityEngine;

namespace PEV.Events.ColorGrading
{
    /// <summary>
    /// Full 100%-parity self-contained Color Grading native .event module.
    /// Supports Replace/Stack multi-layer animated crossfades with 11 easings, RGB Gain/Offset,
    /// 4-way Lift/Gamma/Gain/Offset color wheels, Master/R/G/B + Hue curves, 8-band HSL ranges,
    /// bundled & hot-reloading custom .cube LUTs, live Histogram/Parade/Waveform scopes, and
    /// full native Undo/Redo via PEV.Contracts. Zero code in PEV.Core.
    /// </summary>
    public sealed class ColorGradingModule : IPevEventModule, IExportAssetProvider
    {
        private static readonly Dictionary<string, string> BundledLuts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["BundledTealOrange"] = "assets/luts/teal-orange.cube",
            ["BundledBleachBypass"] = "assets/luts/bleach-bypass.cube",
            ["BundledWarmFilm"] = "assets/luts/warm-film.cube",
            ["teal-orange"] = "assets/luts/teal-orange.cube",
            ["bleach-bypass"] = "assets/luts/bleach-bypass.cube",
            ["warm-film"] = "assets/luts/warm-film.cube"
        };

        private IPackageContext _pkg;
        private ICoreServices _core;
        private Shader _shader;
        private readonly Dictionary<string, (ParsedCubeLut Lut, long StampTicks)> _lutCache =
            new Dictionary<string, (ParsedCubeLut, long)>(StringComparer.OrdinalIgnoreCase);

        internal RenderTexture EditorScopeRt;
        internal bool ScopeCaptureRequested;

        public void Initialize(IPackageContext package, ICoreServices core)
        {
            _pkg = package;
            _core = core;
            // Export creates a read-only ExportScope on purpose (it must never load a second
            // live bundle). Only CollectExportAssets runs on this instance, so skip GPU loads.
            // ScopedServices wraps core.Game, so the explicit capability is the reliable marker.
            if (core.HasCapability("scope.export-only")) return;
            var bundle = _pkg.Assets.LoadAssetBundle("assets/color-grading.bundle");
            if (bundle != null)
            {
                _shader = bundle.LoadAsset<Shader>("ColorGrading") ?? bundle.LoadAsset<Shader>("Hidden/PEV/ColorGrading");
                if (_shader == null)
                    foreach (var s in bundle.LoadAllAssets<Shader>()) { _shader = s; break; }
            }
            if (_shader == null) _pkg.Log.Warn("ColorGrading shader not found in assets/color-grading.bundle");
        }

        internal Shader Shader => _shader;
        internal IPackageContext Package => _pkg;

        public IReadOnlyList<ExportAssetRequest> CollectExportAssets(IReadOnlyList<IParamSnapshot> instances)
        {
            var list = new List<ExportAssetRequest>();
            if (instances == null) return list;
            foreach (var inst in instances)
            {
                string lutFile = inst?.GetString("lutFile", "");
                if (!string.IsNullOrWhiteSpace(lutFile))
                    list.Add(new ExportAssetRequest(lutFile.Trim(), required: true));
            }
            return list;
        }
        internal ICoreServices Core => _core;

        internal ParsedCubeLut LoadLut(string preset, string customFile)
        {
            if (!string.IsNullOrEmpty(preset) && BundledLuts.TryGetValue(preset, out var assetPath))
            {
                string key = "bundle:" + assetPath;
                if (_lutCache.TryGetValue(key, out var cached)) return cached.Lut;
                var parsed = ParsedCubeLut.Parse(_pkg.Assets.ReadAllText(assetPath));
                _lutCache[key] = (parsed, 0L);
                return parsed;
            }

            if (string.IsNullOrWhiteSpace(customFile)) return null;
            string full = _pkg.ResolveChartFile(customFile.Trim());
            if (string.IsNullOrEmpty(full) || !File.Exists(full)) return null;

            long stamp = File.GetLastWriteTimeUtc(full).Ticks;
            string fkey = "file:" + full;
            if (_lutCache.TryGetValue(fkey, out var existing) && existing.StampTicks == stamp)
                return existing.Lut;

            existing.Lut?.Dispose();
            var fresh = ParsedCubeLut.Parse(File.ReadAllText(full));
            _lutCache[fkey] = (fresh, stamp);
            return fresh;
        }

        internal void CaptureScope(RenderTexture graded)
        {
            if (!ScopeCaptureRequested || graded == null) return;
            if (EditorScopeRt == null || !EditorScopeRt.IsCreated())
            {
                EditorScopeRt = new RenderTexture(160, 90, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                EditorScopeRt.Create();
            }
            Graphics.Blit(graded, EditorScopeRt);
        }

        public IEventRuntime CreateRuntime(IRuntimeSession session)
        {
            if (session != null && session.IsCompileOnly) return null;
            return new ColorGradingRuntime(this, session?.ResourceOwnerId ?? _pkg.PackageId);
        }

        public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) =>
            new ColorGradingEditorPreview(this, editor?.ResourceOwnerId ?? _pkg.PackageId);
        public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => new ColorGradingInspectorWidget(this, editor);

        public void Dispose()
        {
            foreach (var entry in _lutCache.Values) entry.Lut?.Dispose();
            _lutCache.Clear();
            if (EditorScopeRt != null) { EditorScopeRt.Release(); UnityEngine.Object.Destroy(EditorScopeRt); EditorScopeRt = null; }
            _shader = null;
        }

        internal static float EvaluateEase(string name, float p)
        {
            p = Mathf.Clamp01(p);
            switch (name)
            {
                case "Linear": return p;
                case "InSine": return 1f - Mathf.Cos(p * Mathf.PI * 0.5f);
                case "OutSine": return Mathf.Sin(p * Mathf.PI * 0.5f);
                case "InOutSine": return -(Mathf.Cos(Mathf.PI * p) - 1f) * 0.5f;
                case "InQuad": return p * p;
                case "OutQuad": return 1f - (1f - p) * (1f - p);
                case "InOutQuad": return p < 0.5f ? 2f * p * p : 1f - Mathf.Pow(-2f * p + 2f, 2f) * 0.5f;
                case "InCubic": return p * p * p;
                case "InOutCubic": return p < 0.5f ? 4f * p * p * p : 1f - Mathf.Pow(-2f * p + 2f, 3f) * 0.5f;
                case "OutExpo": return p >= 1f ? 1f : 1f - Mathf.Pow(2f, -10f * p);
                default: return 1f - Mathf.Pow(1f - p, 3f); // OutCubic
            }
        }

        internal static Vector2 ReadVec2(IParamSnapshot snap, string name)
        {
            if (snap == null || !snap.Raw.TryGetValue(name, out var raw) || raw == null) return Vector2.zero;
            if (raw is Vector2 v) return v;
            if (raw is IList<object> list && list.Count >= 2)
            {
                try
                {
                    return new Vector2(
                        Convert.ToSingle(list[0], CultureInfo.InvariantCulture),
                        Convert.ToSingle(list[1], CultureInfo.InvariantCulture));
                }
                catch { }
            }
            return Vector2.zero;
        }

        internal static Vector4[] ParseHslBands(string text)
        {
            var bands = new Vector4[8];
            var parts = string.IsNullOrEmpty(text) ? Array.Empty<string>() : text.Split(';');
            for (int i = 0; i < 8; i++)
            {
                if (i < parts.Length)
                {
                    var f = parts[i].Split(',');
                    if (f.Length >= 3)
                    {
                        float.TryParse(f[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float h);
                        float.TryParse(f[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float s);
                        float.TryParse(f[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float l);
                        bands[i] = new Vector4(h, s, l, 1f);
                        continue;
                    }
                }
                bands[i] = new Vector4(0f, 0f, 0f, 1f);
            }
            return bands;
        }

        internal static string FormatHslBands(Vector4[] bands)
        {
            var parts = new string[8];
            for (int i = 0; i < 8; i++)
            {
                var b = bands[i];
                parts[i] = string.Format(CultureInfo.InvariantCulture, "{0:0.##},{1:0.##},{2:0.##}", b.x, b.y, b.z);
            }
            return string.Join(";", parts);
        }

        internal sealed class GradeLayer : IDisposable
        {
            private readonly ColorGradingModule _mod;
            internal readonly Material Mat;
            private readonly Texture2D _curveTex;
            private readonly Texture2D _hueTex;
            private string _curveStamp = "";
            private string _hueStamp = "";

            internal bool Active;
            internal float Weight = 1f;
            internal double StartTime;
            internal double DurationSec;
            internal string EaseName = "OutCubic";
            internal bool IsFadingOut;
            internal double FadeOutStart;
            internal double FadeOutDuration;
            internal float FadeOutFromWeight;

            internal GradeLayer(ColorGradingModule mod)
            {
                _mod = mod;
                if (mod.Shader != null) Mat = new Material(mod.Shader);
                _curveTex = new Texture2D(256, 1, TextureFormat.RGBAHalf, false, true)
                { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                _hueTex = new Texture2D(256, 1, TextureFormat.RGBAHalf, false, true)
                { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            }

            internal void Configure(IParamSnapshot snap, float weight)
            {
                if (Mat == null || snap == null || !snap.Enabled || !snap.GetBool("enabled", true))
                {
                    Active = false;
                    return;
                }
                float strength = Mathf.Clamp01(snap.GetFloat("strength", 1f));
                if (strength <= 1e-4f) { Active = false; return; }

                Active = true;
                Weight = Mathf.Clamp01(weight);
                Mat.SetFloat("_PEVWeight", Weight);
                Mat.SetFloat("_PEVLinearProject", QualitySettings.activeColorSpace == ColorSpace.Linear ? 1f : 0f);
                Mat.SetFloat("_Strength", strength);
                Mat.SetFloat("_Exposure", snap.GetFloat("exposure", 0f));
                Mat.SetFloat("_Brightness", snap.GetFloat("brightness", 0f));
                Mat.SetFloat("_Contrast", snap.GetFloat("contrast", 0f));
                Mat.SetFloat("_Saturation", snap.GetFloat("saturation", 0f));
                Mat.SetFloat("_Vibrance", snap.GetFloat("vibrance", 0f));
                Mat.SetFloat("_Temperature", snap.GetFloat("temperature", 0f));
                Mat.SetFloat("_Tint", snap.GetFloat("tint", 0f));
                Mat.SetFloat("_Highlights", snap.GetFloat("highlights", 0f));
                Mat.SetFloat("_Shadows", snap.GetFloat("shadows", 0f));
                Mat.SetFloat("_Whites", snap.GetFloat("whites", 0f));
                Mat.SetFloat("_Blacks", snap.GetFloat("blacks", 0f));
                Mat.SetFloat("_Gamma", Mathf.Clamp(snap.GetFloat("gamma", 1f), 0.2f, 5f));

                Mat.SetVector("_GainRGB", new Vector4(
                    snap.GetFloat("gainR", 1f), snap.GetFloat("gainG", 1f), snap.GetFloat("gainB", 1f), 1f));
                Mat.SetVector("_OffsetRGB", new Vector4(
                    snap.GetFloat("offsetR", 0f), snap.GetFloat("offsetG", 0f), snap.GetFloat("offsetB", 0f), 0f));

                Vector2 lift = ReadVec2(snap, "liftXY");
                Vector2 gammaW = ReadVec2(snap, "gammaXY");
                Vector2 gainW = ReadVec2(snap, "gainXY");
                Vector2 offsetW = ReadVec2(snap, "offsetXY");
                Mat.SetVector("_Lift", new Vector4(lift.x, lift.y, snap.GetFloat("liftL", 0f), 0f));
                Mat.SetVector("_GammaWheel", new Vector4(gammaW.x, gammaW.y, snap.GetFloat("gammaL", 0f), 0f));
                Mat.SetVector("_GainWheel", new Vector4(gainW.x, gainW.y, snap.GetFloat("gainL", 0f), 0f));
                Mat.SetVector("_OffsetWheel", new Vector4(offsetW.x, offsetW.y, snap.GetFloat("offsetL", 0f), 0f));

                Mat.SetVectorArray("_HslBands", ParseHslBands(snap.GetString("hslBands", "")));

                // RGB + Master curves
                string cm = snap.GetString("curveMaster", "0,0;1,1");
                string cr = snap.GetString("curveRed", "0,0;1,1");
                string cg = snap.GetString("curveGreen", "0,0;1,1");
                string cb = snap.GetString("curveBlue", "0,0;1,1");
                string cStamp = cm + "|" + cr + "|" + cg + "|" + cb;
                bool cUsed = !CurveBaker.IsIdentity(CurveBaker.ParsePoints(cm)) ||
                             !CurveBaker.IsIdentity(CurveBaker.ParsePoints(cr)) ||
                             !CurveBaker.IsIdentity(CurveBaker.ParsePoints(cg)) ||
                             !CurveBaker.IsIdentity(CurveBaker.ParsePoints(cb));
                if (cStamp != _curveStamp)
                {
                    _curveStamp = cStamp;
                    if (cUsed) CurveBaker.BakeRgbaCurveTexture(_curveTex, cm, cr, cg, cb);
                }
                Mat.SetFloat("_CurveEnabled", cUsed ? 1f : 0f);
                Mat.SetTexture("_CurveTex", _curveTex);

                // Hue vs Hue / Sat / Luma curves (neutral = flat 0.5)
                string hh = snap.GetString("hueVsHue", "0,0.5;1,0.5");
                string hs = snap.GetString("hueVsSat", "0,0.5;1,0.5");
                string hl = snap.GetString("hueVsLuma", "0,0.5;1,0.5");
                string hStamp = hh + "|" + hs + "|" + hl;
                bool hUsed = !IsFlatHalf(hh) || !IsFlatHalf(hs) || !IsFlatHalf(hl);
                if (hStamp != _hueStamp)
                {
                    _hueStamp = hStamp;
                    if (hUsed) CurveBaker.BakeRgbaCurveTexture(_hueTex, "0,0.5;1,0.5", hh, hs, hl);
                }
                Mat.SetFloat("_HueCurveEnabled", hUsed ? 1f : 0f);
                Mat.SetTexture("_HueCurves", _hueTex);

                // LUT
                float lutStr = Mathf.Clamp01(snap.GetFloat("lutStrength", 1f));
                var lut = lutStr > 1e-4f
                    ? _mod.LoadLut(snap.GetString("lutPreset", "None"), snap.GetString("lutFile", ""))
                    : null;
                if (lut != null)
                {
                    Mat.SetFloat("_LutEnabled", 1f);
                    Mat.SetFloat("_LutSize", lut.Size);
                    Mat.SetFloat("_LutMode", lut.Is3D ? 0f : 1f);
                    Mat.SetFloat("_LutStrength", lutStr);
                    Mat.SetVector("_LutDomainMin", new Vector4(lut.DomainMin.x, lut.DomainMin.y, lut.DomainMin.z, 0f));
                    Mat.SetVector("_LutDomainMax", new Vector4(lut.DomainMax.x, lut.DomainMax.y, lut.DomainMax.z, 1f));
                    if (lut.Is3D && lut.VolumeTexture != null) Mat.SetTexture("_LutTex", lut.VolumeTexture);
                    if (!lut.Is3D && lut.StripTexture != null) Mat.SetTexture("_LutTex2D", lut.StripTexture);
                }
                else
                {
                    Mat.SetFloat("_LutEnabled", 0f);
                }
            }

            internal void SetWeight(float w)
            {
                Weight = Mathf.Clamp01(w);
                if (Mat != null) Mat.SetFloat("_PEVWeight", Weight);
            }

            private static bool IsFlatHalf(string spec)
            {
                var pts = CurveBaker.ParsePoints(spec, defaultIdentity: false);
                if (pts.Count == 0) return true;
                for (int i = 0; i < pts.Count; i++)
                    if (Mathf.Abs(pts[i].Y - 0.5f) > 1e-3f) return false;
                return true;
            }

            public void Dispose()
            {
                Active = false;
                if (Mat != null) UnityEngine.Object.Destroy(Mat);
                if (_curveTex != null) UnityEngine.Object.Destroy(_curveTex);
                if (_hueTex != null) UnityEngine.Object.Destroy(_hueTex);
            }
        }

        private sealed class ColorGradingRuntime : IEventRuntime
        {
            private readonly ColorGradingModule _mod;
            private readonly List<GradeLayer> _layers = new List<GradeLayer>();
            private readonly IDisposable _pass;

            internal ColorGradingRuntime(ColorGradingModule mod, string ownerId)
            {
                _mod = mod;
                _pass = mod.Core.CameraPasses.RegisterPass(
                    new CameraPassDescriptor(ownerId, "ColorGrading", CameraTargetKind.Main, CameraPassStage.AfterPost, 100),
                    RenderChain);
            }

            public void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances) { }
            public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances) => ClearLayers();

            public void OnTrigger(IParamSnapshot instance, TriggerContext ctx)
            {
                if (instance == null || !instance.Enabled || !instance.GetBool("enabled", true)) return;
                bool isStack = string.Equals(instance.GetString("mode", "Replace"), "Stack", StringComparison.OrdinalIgnoreCase);
                double beats = Math.Max(0.0, Math.Min(64.0, instance.GetDouble("duration", 0.0)));
                double durSec = _mod.Core.Game.Chart.BeatsToSeconds(beats, ctx.Floor);
                string ease = instance.GetString("ease", "OutCubic");

                double eventTime = (!double.IsNaN(ctx.TriggerTimeSeconds) && !double.IsInfinity(ctx.TriggerTimeSeconds))
                    ? ctx.TriggerTimeSeconds
                    : ctx.SongPositionSeconds;
                bool alreadyCompleted = durSec <= 1e-4 || (ctx.SongPositionSeconds >= eventTime + durSec);

                if (!isStack)
                {
                    if (alreadyCompleted)
                    {
                        ClearLayers();
                    }
                    else
                    {
                        foreach (var old in _layers)
                        {
                            old.IsFadingOut = true;
                            old.FadeOutStart = eventTime;
                            old.FadeOutDuration = durSec;
                            old.FadeOutFromWeight = old.Weight;
                        }
                    }
                }

                var layer = new GradeLayer(_mod)
                {
                    StartTime = eventTime,
                    DurationSec = durSec,
                    EaseName = ease
                };
                float initialW = alreadyCompleted
                    ? 1f
                    : EvaluateEase(ease, Mathf.Clamp01((float)((ctx.SongPositionSeconds - eventTime) / durSec)));
                layer.Configure(instance, initialW);
                if (layer.Active) _layers.Add(layer);
                else layer.Dispose();
            }

            public void OnFrameUpdate(FrameContext ctx)
            {
                for (int i = _layers.Count - 1; i >= 0; i--)
                {
                    var l = _layers[i];
                    if (l.IsFadingOut)
                    {
                        float p = l.FadeOutDuration <= 1e-4 ? 1f : (float)((ctx.SongPositionSeconds - l.FadeOutStart) / l.FadeOutDuration);
                        if (p >= 1f) { l.Dispose(); _layers.RemoveAt(i); continue; }
                        l.SetWeight(l.FadeOutFromWeight * (1f - Mathf.Clamp01(p)));
                    }
                    else if (l.DurationSec > 1e-4)
                    {
                        float p = (float)((ctx.SongPositionSeconds - l.StartTime) / l.DurationSec);
                        l.SetWeight(EvaluateEase(l.EaseName, p));
                    }
                }
            }

            public void OnLateUpdate(FrameContext ctx) { }
            public void OnPauseChanged(bool paused) { }
            public void OnRewind(RewindContext ctx) => ClearLayers();

            private void RenderChain(RenderTexture src, RenderTexture dst, CameraPassContext ctx)
            {
                var active = new List<GradeLayer>();
                for (int i = 0; i < _layers.Count; i++)
                    if (_layers[i].Active && _layers[i].Weight > 1e-4f && _layers[i].Mat != null) active.Add(_layers[i]);

                if (active.Count == 0) { Graphics.Blit(src, dst); return; }
                if (active.Count == 1) { Graphics.Blit(src, dst, active[0].Mat, 0); return; }

                var desc = src.descriptor; desc.depthBufferBits = 0;
                RenderTexture cur = src, tA = null, tB = null;
                try
                {
                    for (int i = 0; i < active.Count; i++)
                    {
                        bool last = i == active.Count - 1;
                        RenderTexture next = last ? dst : (ReferenceEquals(cur, tA) ? (tB ?? (tB = RenderTexture.GetTemporary(desc))) : (tA ?? (tA = RenderTexture.GetTemporary(desc))));
                        Graphics.Blit(cur, next, active[i].Mat, 0);
                        cur = next;
                    }
                }
                finally
                {
                    if (tA != null) RenderTexture.ReleaseTemporary(tA);
                    if (tB != null) RenderTexture.ReleaseTemporary(tB);
                }
            }

            private void ClearLayers()
            {
                foreach (var l in _layers) l.Dispose();
                _layers.Clear();
            }

            public void Dispose()
            {
                _pass?.Dispose();
                ClearLayers();
            }
        }

        private sealed class ColorGradingEditorPreview : IEditorPreviewSession
        {
            private readonly ColorGradingModule _mod;
            private readonly GradeLayer _layer;
            private readonly IDisposable _pass;
            private IReadOnlyList<IParamSnapshot> _instances = Array.Empty<IParamSnapshot>();
            private string _selectedUid;

            internal ColorGradingEditorPreview(ColorGradingModule mod, string ownerId)
            {
                _mod = mod;
                _layer = new GradeLayer(mod);
                _pass = mod.Core.CameraPasses.RegisterPass(
                    new CameraPassDescriptor(ownerId, "ColorGrading.Preview", CameraTargetKind.Main, CameraPassStage.AfterPost, 90),
                    (src, dst, ctx) =>
                    {
                        if (!ctx.IsEditorPreview || !_layer.Active || _layer.Mat == null)
                        {
                            Graphics.Blit(src, dst);
                            if (ctx.IsEditorPreview) _mod.CaptureScope(src);
                        }
                        else
                        {
                            Graphics.Blit(src, dst, _layer.Mat, 0);
                            _mod.CaptureScope(dst);
                        }
                    });
            }

            public void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances)
            {
                _instances = instances ?? Array.Empty<IParamSnapshot>();
                RefreshPreview();
            }

            public void OnSelectionChanged(IReadOnlyList<IParamSnapshot> selection)
            {
                _selectedUid = null;
                if (selection != null)
                {
                    for (int i = 0; i < selection.Count; i++)
                    {
                        var s = selection[i];
                        if (s != null && string.Equals(s.EventId, "pev.color-grading", StringComparison.Ordinal))
                        {
                            _selectedUid = s.Uid.Value;
                            break;
                        }
                    }
                }
                RefreshPreview();
            }

            private void RefreshPreview()
            {
                IParamSnapshot selectedMatch = null;
                IParamSnapshot fallbackLast = null;
                if (_instances != null)
                {
                    for (int i = 0; i < _instances.Count; i++)
                    {
                        var s = _instances[i];
                        if (s == null || !s.Enabled || !s.GetBool("enabled", true)) continue;
                        fallbackLast = s;
                        if (!string.IsNullOrEmpty(_selectedUid) && string.Equals(s.Uid.Value, _selectedUid, StringComparison.Ordinal))
                            selectedMatch = s;
                    }
                }
                var active = selectedMatch ?? fallbackLast;
                if (active != null) _layer.Configure(active, 1f);
                else _layer.Active = false;
            }

            public void OnTransactionApplied(EditorTransactionKind kind) => RefreshPreview();
            public void OnEditorUpdate(float dt) { }
            public void OnEditorLateUpdate(float dt) { }

            public void Dispose()
            {
                _pass?.Dispose();
                _layer.Dispose();
            }
        }

        private sealed class ColorGradingInspectorWidget : IInspectorWidget
        {
            private readonly ColorGradingModule _mod;
            private readonly IEditorHost _editor;
            private readonly LiveScopeAnalyzer _scopes = new LiveScopeAnalyzer();
            private IParamMutation _target;
            private IDisposable _gesture;
            private string _lastWriteError;
            private int _tab;
            private int _curveChannel;
            private int _hueChannel;
            private int _hslBand;
            private int _dragPoint = -1;
            private readonly bool[] _wheelDrag = new bool[4];
            private Rect _windowRect = new Rect(24, 96, 330, 400);

            private static readonly string[] HslNames = { "红", "橙", "黄", "绿", "青", "蓝", "紫", "洋红" };

            internal ColorGradingInspectorWidget(ColorGradingModule mod, IEditorHost editor)
            {
                _mod = mod;
                _editor = editor;
            }

            // Core re-publishes the selection (fresh mutation handles, same UID) after every write and
            // broadcasts Commit after every transaction. Interaction state has to survive both, and a
            // drag owns a single transaction from its first changed event until the mouse is released,
            // so one drag produces one undo record instead of one per OnGUI event.
            public void OnSelectionChanged(IReadOnlyList<IParamMutation> selection)
            {
                var next = selection != null && selection.Count > 0 ? selection[0] : null;
                bool sameTarget = next != null && _target != null &&
                    string.Equals(next.Uid.Value, _target.Uid.Value, StringComparison.Ordinal);
                if (!sameTarget)
                {
                    EndGesture();
                    ResetDragState();
                }
                _target = next;
                _mod.ScopeCaptureRequested = _target != null && _tab == 4;
            }

            public void OnTransactionApplied(EditorTransactionKind kind)
            {
                if (kind != EditorTransactionKind.Commit)
                {
                    EndGesture();
                    return;
                }
                if (_gesture == null) ResetDragState();
            }

            public void OnDrawOverlayGui(Rect safeArea)
            {
                if (_target == null)
                {
                    EndGesture();
                    _mod.ScopeCaptureRequested = false;
                    return;
                }
                _mod.ScopeCaptureRequested = _tab == 4;
                try
                {
                    _windowRect = GUI.Window(772104, _windowRect, DrawWindow, "Color Grading — 专业调色台");
                }
                catch
                {
                    // Never leak an open gesture: its SaveStateScope keeps editor.changingState raised,
                    // which would make every later native SaveState a silent no-op this session.
                    EndGesture();
                    throw;
                }
                if (_gesture != null && !Input.GetMouseButton(0)) EndGesture();
            }

            private void ResetDragState()
            {
                _dragPoint = -1;
                Array.Clear(_wheelDrag, 0, _wheelDrag.Length);
            }

            private void EndGesture()
            {
                ResetDragState();
                var gesture = _gesture;
                _gesture = null;
                if (gesture == null) return;
                try { gesture.Dispose(); }
                catch (Exception e) { Report("Color Grading commit failed: " + e.Message); }
            }

            private void Report(string message)
            {
                if (string.IsNullOrEmpty(message) || message == _lastWriteError) return;
                _lastWriteError = message;
                try { _editor.ReportDiagnostic(DiagnosticLevel.Warning, message); } catch { }
            }

            // Discrete controls (toggle, buttons): exactly one transaction per click.
            private void ApplyOnce(string label, string param, object value)
            {
                if (_target == null) return;
                using (_editor.BeginTransaction(label))
                {
                    if (!_target.TrySet(param, value, out string error)) Report(error ?? ("write failed: " + param));
                }
            }

            // Continuous controls (curve drags, wheels, sliders): the first change opens the gesture
            // transaction, later events of the same drag write into it, and the mouse release commits.
            private void ApplyDrag(string label, string param, object value)
            {
                if (_target == null) return;
                if (_gesture == null)
                {
                    if (!_target.IsAlive) return;
                    _gesture = _editor.BeginTransaction(label);
                }
                if (!_target.TrySet(param, value, out string error))
                {
                    Report(error ?? ("write failed: " + param));
                    EndGesture();
                }
            }

            private void DrawWindow(int id)
            {
                if (_target == null) return;
                GUILayout.BeginHorizontal();
                bool enabled = _target.GetBool("enabled", true);
                bool nextEnabled = GUILayout.Toggle(enabled, "启用对比");
                if (nextEnabled != enabled) ApplyOnce("CG.Toggle", "enabled", nextEnabled);
                GUILayout.EndHorizontal();

                _tab = GUILayout.Toolbar(_tab, new[] { "曲线", "色相", "色轮", "HSL", "示波器" });
                GUILayout.Space(4);

                if (_tab == 0) DrawRgbCurves();
                else if (_tab == 1) DrawHueCurves();
                else if (_tab == 2) DrawWheels();
                else if (_tab == 3) DrawHsl();
                else DrawScopes();

                GUI.DragWindow(new Rect(0, 0, 10000, 22));
            }

            private void DrawRgbCurves()
            {
                string[] chNames = { "主曲线", "红", "绿", "蓝" };
                string[] chParams = { "curveMaster", "curveRed", "curveGreen", "curveBlue" };
                Color[] chColors = { Color.white, new Color(1f, 0.35f, 0.35f), new Color(0.35f, 1f, 0.45f), new Color(0.4f, 0.65f, 1f) };

                _curveChannel = GUILayout.Toolbar(_curveChannel, chNames);
                string param = chParams[_curveChannel];
                string spec = _target.GetString(param, "0,0;1,1");

                Rect r = GUILayoutUtility.GetRect(290, 210);
                if (ImGuiColorControls.DrawCurveBox(r, ref spec, ref _dragPoint, chColors[_curveChannel]))
                {
                    ApplyDrag("CG.Curve", param, spec);
                }

                GUILayout.BeginHorizontal();
                if (GUILayout.Button("S 曲线")) ApplyOnce("CG.Preset", param, "0,0;0.25,0.15;0.75,0.85;1,1");
                if (GUILayout.Button("高反差")) ApplyOnce("CG.Preset", param, "0,0;0.35,0.2;0.65,0.8;1,1");
                if (GUILayout.Button("褪色")) ApplyOnce("CG.Preset", param, "0,0.08;1,0.95");
                if (GUILayout.Button("重置")) ApplyOnce("CG.Reset", param, "0,0;1,1");
                GUILayout.EndHorizontal();
            }

            private void DrawHueCurves()
            {
                string[] names = { "色相→色相", "色相→饱和", "色相→亮度" };
                string[] keys = { "hueVsHue", "hueVsSat", "hueVsLuma" };
                _hueChannel = GUILayout.Toolbar(_hueChannel, names);
                string key = keys[_hueChannel];
                string spec = _target.GetString(key, "0,0.5;1,0.5");

                Rect r = GUILayoutUtility.GetRect(290, 210);
                if (ImGuiColorControls.DrawCurveBox(r, ref spec, ref _dragPoint, new Color(1f, 0.8f, 0.3f)))
                {
                    ApplyDrag("CG.HueCurve", key, spec);
                }
                if (GUILayout.Button("重置为中线 (0.5)"))
                {
                    ApplyOnce("CG.HueReset", key, "0,0.5;1,0.5");
                }
            }

            private void DrawWheels()
            {
                string[] labels = { "提升 Lift", "中间调 Gamma", "增益 Gain", "偏移 Offset" };
                string[] xyKeys = { "liftXY", "gammaXY", "gainXY", "offsetXY" };
                string[] lKeys = { "liftL", "gammaL", "gainL", "offsetL" };

                for (int row = 0; row < 2; row++)
                {
                    GUILayout.BeginHorizontal();
                    for (int col = 0; col < 2; col++)
                    {
                        int i = row * 2 + col;
                        GUILayout.BeginVertical(GUILayout.Width(148));
                        Vector2 xy = ReadVec2(_target, xyKeys[i]);
                        Rect r = GUILayoutUtility.GetRect(140, 105);
                        if (ImGuiColorControls.DrawWheel(r, ref xy, ref _wheelDrag[i], labels[i]))
                        {
                            ApplyDrag("CG.Wheel", xyKeys[i], xy);
                        }
                        float lv = _target.GetFloat(lKeys[i], 0f);
                        float nextLv = GUILayout.HorizontalSlider(lv, -1f, 1f);
                        if (Mathf.Abs(nextLv - lv) > 1e-4f)
                        {
                            ApplyDrag("CG.WheelLuma", lKeys[i], nextLv);
                        }
                        GUILayout.EndVertical();
                    }
                    GUILayout.EndHorizontal();
                }
            }

            private void DrawHsl()
            {
                _hslBand = GUILayout.SelectionGrid(_hslBand, HslNames, 4);
                var bands = ParseHslBands(_target.GetString("hslBands", ""));
                var b = bands[_hslBand];

                GUILayout.Space(6);
                GUILayout.Label($"[{HslNames[_hslBand]}] 色相偏移: {b.x:0.0}°");
                float nh = GUILayout.HorizontalSlider(b.x, -60f, 60f);
                GUILayout.Label($"饱和度: {b.y:0.00}");
                float ns = GUILayout.HorizontalSlider(b.y, -1f, 1f);
                GUILayout.Label($"明度: {b.z:0.00}");
                float nl = GUILayout.HorizontalSlider(b.z, -1f, 1f);

                if (Mathf.Abs(nh - b.x) > 1e-3f || Mathf.Abs(ns - b.y) > 1e-3f || Mathf.Abs(nl - b.z) > 1e-3f)
                {
                    bands[_hslBand] = new Vector4(nh, ns, nl, 1f);
                    ApplyDrag("CG.Hsl", "hslBands", FormatHslBands(bands));
                }

                GUILayout.Space(8);
                if (GUILayout.Button("重置当前色段"))
                {
                    bands[_hslBand] = new Vector4(0f, 0f, 0f, 1f);
                    ApplyOnce("CG.HslReset", "hslBands", FormatHslBands(bands));
                }
            }

            private void DrawScopes()
            {
                _scopes.RefreshFrom(_mod.EditorScopeRt);
                if (!_scopes.Ready)
                {
                    GUILayout.Label("等待画面捕获...");
                    return;
                }
                GUILayout.Label("直方图 (Histogram)");
                GUI.DrawTexture(GUILayoutUtility.GetRect(290, 72), _scopes.HistogramTexture, ScaleMode.StretchToFill);
                GUILayout.Label("RGB 分量图 (Parade)");
                GUI.DrawTexture(GUILayoutUtility.GetRect(290, 72), _scopes.ParadeTexture, ScaleMode.StretchToFill);
                GUILayout.Label("亮度波形图 (Waveform)");
                GUI.DrawTexture(GUILayoutUtility.GetRect(290, 72), _scopes.WaveformTexture, ScaleMode.StretchToFill);
            }

            public void MountUnityUi(RectTransform hostContainer) { }

            public void Dispose()
            {
                EndGesture();
                _mod.ScopeCaptureRequested = false;
                _scopes.Dispose();
                _target = null;
            }
        }
    }
}
