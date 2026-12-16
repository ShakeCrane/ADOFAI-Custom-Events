using System;
using System.Collections.Generic;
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
    /// Self-contained Color Grading native .event module.
    /// Owns its camera post-process pass, .cube LUT parser, curve LUT baker, and interactive IMGUI inspector.
    /// Zero code in PEV.Core.
    /// </summary>
    public sealed class ColorGradingModule : IPevEventModule
    {
        private IPackageContext _pkg;
        private ICoreServices _core;
        private Shader _shader;
        private readonly Dictionary<string, ParsedCubeLut> _lutCache = new Dictionary<string, ParsedCubeLut>(StringComparer.OrdinalIgnoreCase);

        public void Initialize(IPackageContext package, ICoreServices core)
        {
            _pkg = package;
            _core = core;
            var bundle = _pkg.Assets.LoadAssetBundle("assets/color-grading.bundle");
            if (bundle != null)
            {
                _shader = bundle.LoadAsset<Shader>("ColorGrading") ?? bundle.LoadAsset<Shader>("Hidden/PEV/ColorGrading");
                if (_shader == null)
                {
                    foreach (var s in bundle.LoadAllAssets<Shader>())
                    {
                        _shader = s;
                        break;
                    }
                }
            }
            if (_shader == null) _pkg.Log.Warn("ColorGrading shader not found in assets/color-grading.bundle");
        }

        internal Shader Shader => _shader;
        internal IPackageContext Package => _pkg;
        internal ICoreServices Core => _core;

        internal ParsedCubeLut LoadLut(string preset, string customFile)
        {
            string key = !string.IsNullOrEmpty(preset) && !string.Equals(preset, "None", StringComparison.OrdinalIgnoreCase)
                ? "preset:" + preset
                : (!string.IsNullOrEmpty(customFile) ? "file:" + customFile : null);
            if (key == null) return null;

            if (_lutCache.TryGetValue(key, out var cached)) return cached;

            string text = null;
            if (key.StartsWith("preset:", StringComparison.Ordinal))
            {
                string assetPath = "assets/luts/" + preset + ".cube";
                text = _pkg.Assets.ReadAllText(assetPath);
            }
            else
            {
                string full = _pkg.ResolveChartFile(customFile);
                if (!string.IsNullOrEmpty(full) && File.Exists(full))
                    text = File.ReadAllText(full);
            }

            var parsed = string.IsNullOrEmpty(text) ? null : ParsedCubeLut.Parse(text);
            _lutCache[key] = parsed;
            return parsed;
        }

        public IEventRuntime CreateRuntime(IRuntimeSession session) => new ColorGradingRuntime(this);
        public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) => new ColorGradingEditorPreview(this);
        public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => new ColorGradingInspectorWidget(this, editor);

        public void Dispose()
        {
            foreach (var lut in _lutCache.Values) lut?.Dispose();
            _lutCache.Clear();
            _shader = null;
        }

        internal sealed class GradeMaterialState : IDisposable
        {
            private readonly ColorGradingModule _mod;
            internal readonly Material Mat;
            private readonly Texture2D _curveTex;
            private string _lastCurveStamp = "";
            private bool _active;

            internal bool IsActive => _active && Mat != null;

            internal GradeMaterialState(ColorGradingModule mod)
            {
                _mod = mod;
                if (mod.Shader != null) Mat = new Material(mod.Shader);
                _curveTex = new Texture2D(256, 1, TextureFormat.RGBAHalf, false, true)
                {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
            }

            internal void Apply(IParamSnapshot snap)
            {
                if (Mat == null || snap == null || !snap.Enabled || !snap.GetBool("enabled", true))
                {
                    _active = false;
                    return;
                }

                float strength = Mathf.Clamp01(snap.GetFloat("strength", 1f));
                if (strength <= 1e-4f) { _active = false; return; }

                _active = true;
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
                Mat.SetFloat("_Gamma", Mathf.Clamp(snap.GetFloat("gamma", 1f), 0.1f, 5f));

                string cm = snap.GetString("curveMaster", "0,0;1,1");
                string cr = snap.GetString("curveRed", "0,0;1,1");
                string cg = snap.GetString("curveGreen", "0,0;1,1");
                string cb = snap.GetString("curveBlue", "0,0;1,1");
                string stamp = cm + "|" + cr + "|" + cg + "|" + cb;
                bool curveUsed = !CurveBaker.IsIdentity(CurveBaker.ParsePoints(cm)) ||
                                 !CurveBaker.IsIdentity(CurveBaker.ParsePoints(cr)) ||
                                 !CurveBaker.IsIdentity(CurveBaker.ParsePoints(cg)) ||
                                 !CurveBaker.IsIdentity(CurveBaker.ParsePoints(cb));
                if (stamp != _lastCurveStamp)
                {
                    _lastCurveStamp = stamp;
                    if (curveUsed) CurveBaker.BakeRgbaCurveTexture(_curveTex, cm, cr, cg, cb);
                }
                Mat.SetFloat("_CurveEnabled", curveUsed ? 1f : 0f);
                Mat.SetTexture("_CurveTex", _curveTex);
                Mat.SetFloat("_HueCurveEnabled", 0f);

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

            internal void Clear() => _active = false;

            internal void Render(RenderTexture src, RenderTexture dst)
            {
                if (!_active || Mat == null) Graphics.Blit(src, dst);
                else Graphics.Blit(src, dst, Mat, 0);
            }

            public void Dispose()
            {
                _active = false;
                if (Mat != null) UnityEngine.Object.Destroy(Mat);
                if (_curveTex != null) UnityEngine.Object.Destroy(_curveTex);
            }
        }

        private sealed class ColorGradingRuntime : IEventRuntime
        {
            private readonly GradeMaterialState _state;
            private readonly IDisposable _pass;

            internal ColorGradingRuntime(ColorGradingModule mod)
            {
                _state = new GradeMaterialState(mod);
                _pass = mod.Core.CameraPasses.RegisterPass(
                    new CameraPassDescriptor(mod.Package.PackageId, "ColorGrading", CameraTargetKind.Main, CameraPassStage.AfterPost, 100),
                    (src, dst, _) => _state.Render(src, dst));
            }

            public void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances) { }
            public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances) => _state.Clear();
            public void OnTrigger(IParamSnapshot instance, TriggerContext ctx) => _state.Apply(instance);
            public void OnFrameUpdate(FrameContext ctx) { }
            public void OnLateUpdate(FrameContext ctx) { }
            public void OnPauseChanged(bool paused) { }
            public void OnRewind(RewindContext ctx) => _state.Clear();

            public void Dispose()
            {
                _pass?.Dispose();
                _state.Dispose();
            }
        }

        private sealed class ColorGradingEditorPreview : IEditorPreviewSession
        {
            private readonly GradeMaterialState _state;
            private readonly IDisposable _pass;

            internal ColorGradingEditorPreview(ColorGradingModule mod)
            {
                _state = new GradeMaterialState(mod);
                _pass = mod.Core.CameraPasses.RegisterPass(
                    new CameraPassDescriptor(mod.Package.PackageId, "ColorGrading.Preview", CameraTargetKind.Main, CameraPassStage.AfterPost, 90),
                    (src, dst, ctx) =>
                    {
                        if (!ctx.IsEditorPreview) Graphics.Blit(src, dst);
                        else _state.Render(src, dst);
                    });
            }

            public void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances)
            {
                IParamSnapshot active = null;
                if (instances != null)
                {
                    foreach (var s in instances)
                        if (s != null && s.Enabled && s.GetBool("enabled", true)) active = s;
                }
                if (active != null) _state.Apply(active);
                else _state.Clear();
            }

            public void OnSelectionChanged(IReadOnlyList<IParamSnapshot> selection) { }
            public void OnTransactionApplied(EditorTransactionKind kind) { }
            public void OnEditorUpdate(float deltaTime) { }
            public void OnEditorLateUpdate(float deltaTime) { }

            public void Dispose()
            {
                _pass?.Dispose();
                _state.Dispose();
            }
        }

        private sealed class ColorGradingInspectorWidget : IInspectorWidget
        {
            private readonly IEditorHost _editor;
            private IParamMutation _target;
            private int _curveChannel;
            private int _dragPoint = -1;
            private bool _wheelDrag;
            private Rect _windowRect = new Rect(24, 96, 280, 340);

            internal ColorGradingInspectorWidget(ColorGradingModule mod, IEditorHost editor)
            {
                _editor = editor;
            }

            public void OnSelectionChanged(IReadOnlyList<IParamMutation> selection)
            {
                _target = selection != null && selection.Count > 0 ? selection[0] : null;
                _dragPoint = -1;
                _wheelDrag = false;
            }

            public void OnTransactionApplied(EditorTransactionKind kind)
            {
                _dragPoint = -1;
                _wheelDrag = false;
            }

            public void OnDrawOverlayGui(Rect safeArea)
            {
                if (_target == null) return;
                _windowRect = GUI.Window(772104, _windowRect, DrawWindow, "Color Grading — 曲线与色轮");
            }

            private void DrawWindow(int id)
            {
                if (_target == null) return;
                string[] chNames = { "主曲线", "红", "绿", "蓝" };
                string[] chParams = { "curveMaster", "curveRed", "curveGreen", "curveBlue" };
                Color[] chColors = { Color.white, new Color(1f, 0.35f, 0.35f), new Color(0.35f, 1f, 0.45f), new Color(0.4f, 0.65f, 1f) };

                _curveChannel = GUILayout.Toolbar(_curveChannel, chNames);
                string param = chParams[_curveChannel];
                string spec = _target.GetString(param, "0,0;1,1");

                Rect curveRect = GUILayoutUtility.GetRect(250, 170);
                if (ImGuiColorControls.DrawCurveBox(curveRect, ref spec, ref _dragPoint, chColors[_curveChannel]))
                {
                    using (_editor.BeginTransaction("ColorGrading.Curve"))
                        _target.Set(param, spec);
                }

                GUILayout.BeginHorizontal();
                if (GUILayout.Button("S 曲线"))
                {
                    using (_editor.BeginTransaction("ColorGrading.CurvePreset"))
                        _target.Set(param, "0,0;0.25,0.15;0.75,0.85;1,1");
                }
                if (GUILayout.Button("重置曲线"))
                {
                    using (_editor.BeginTransaction("ColorGrading.CurveReset"))
                        _target.Set(param, "0,0;1,1");
                }
                GUILayout.EndHorizontal();

                GUILayout.Space(4);
                var wb = new Vector2(_target.GetFloat("temperature", 0f) / 100f, _target.GetFloat("tint", 0f) / 100f);
                Rect wheelRect = GUILayoutUtility.GetRect(250, 90);
                if (ImGuiColorControls.DrawWheel(wheelRect, ref wb, ref _wheelDrag, "色温 / 色调 (右键重置)"))
                {
                    using (_editor.BeginTransaction("ColorGrading.WhiteBalance"))
                    {
                        _target.Set("temperature", wb.x * 100f);
                        _target.Set("tint", wb.y * 100f);
                    }
                }

                GUI.DragWindow(new Rect(0, 0, 10000, 22));
            }

            public void MountUnityUi(RectTransform hostContainer) { }
            public void Dispose() { _target = null; }
        }
    }
}
