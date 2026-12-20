import type { EventDef, Param, Project } from './model.js'

const label = (cn: string, en: string) => ({ 'zh-CN': cn, en })
const option = (value: string, cn: string, en: string) => ({ value, label: label(cn, en) })

// Distinguish assemblies even when the package ID contains non-ASCII characters.
function assemblyName(id: string): string {
  let hash = 2166136261
  for (let i = 0; i < id.length; ++i) hash = Math.imul(hash ^ id.charCodeAt(i), 16777619)
  return 'runtime/Showcase.' + (hash >>> 0).toString(16) + '.dll'
}

export function showcase(packageId: string): Project {
  const params: Param[] = []
  const groups: { name: string; label: ReturnType<typeof label>; icon: string; default: boolean }[] = []
  function group(name: string, cn: string, en: string, items: Param[]) {
    groups.push({ name, label: label(cn, en), icon: 'Misc', default: !groups.length })
    for (const param of items) params.push({ group: name, order: params.length, ...param })
  }

  group('Rhythm', '节奏', 'Rhythm', [
    { name: 'hint', type: 'Note', label: label('用法', 'Guide'),
      text: label('在任意地砖添加节奏条。参考砖决定拍长，角度偏移决定触发时机。',
        'Place on any tile. The reference tile sets beat length; angle offset shifts the trigger.') },
    { name: 'mode', type: 'Choice', default: 'Wave', label: label('驱动方式', 'Source'),
      options: [option('Wave', '波浪', 'Wave'), option('Spectrum', '音乐频谱', 'Music spectrum')] },
    { name: 'cycles', type: 'Float', default: 2, min: 0.25, max: 12, hideIf: ['mode', 'Spectrum'],
      label: label('波浪周期数', 'Wave cycles') },
    { name: 'gain', type: 'Float', default: 16, min: 1, max: 100, showIf: ['mode', 'Spectrum'],
      label: label('频谱增益', 'Spectrum gain') },
    { name: 'duration', type: 'Float', default: 4, min: 0.25, max: 32, unit: 'beats', label: label('持续拍数', 'Duration') },
    { name: 'reference', type: 'Tile', default: [0, 'ThisTile'], label: label('速度参考砖', 'Tempo reference') },
    { name: 'angleOffset', type: 'Float', default: 0, unit: '°', label: label('角度偏移', 'Angle offset') },
    { name: 'tag', type: 'String', default: '', label: label('标签', 'Tag') },
  ])
  group('Bars', '节奏条', 'Bars', [
    { name: 'color', type: 'Color', default: '42D9BE', label: label('颜色', 'Tint') },
    { name: 'count', type: 'Int', default: 9, min: 1, max: 12, label: label('条数', 'Bar count') },
    { name: 'strength', type: 'Rating', default: 4, min: 0, max: 5, label: label('亮度', 'Brightness') },
    { name: 'center', type: 'Vector2', default: [0.5, 0.22], label: label('屏幕中心位置', 'Screen center') },
    { name: 'size', type: 'FloatPair', default: [0.42, 0.15], label: label('宽度与高度', 'Width and height') },
    { name: 'preview', type: 'Bool', default: true, label: label('编辑时预览', 'Preview in editor') },
  ])
  group('Effects', '可选效果', 'Optional effects', [
    { name: 'camera', type: 'Choice', default: 'Off', label: label('镜头', 'Camera'),
      options: [option('Off', '关闭', 'Off'), option('Add', '轻微摆动', 'Sway'), option('Override', '覆写缩放', 'Override zoom')] },
    { name: 'flash', type: 'Choice', default: 'Off', label: label('原版闪光', 'Native flash'),
      options: [option('Off', '关闭', 'Off'), option('Compile', '编译时插入', 'Compile'), option('Live', '实时触发', 'Live')] },
    { name: 'ease', type: 'Enum:Ease', default: 'OutQuad', hideIf: ['flash', 'Off'], label: label('闪光缓动', 'Flash easing') },
    { name: 'targetUid', type: 'String', default: '', label: label('跟随装饰 UID', 'Follow decoration UID') },
    { name: 'shader', type: 'Bool', default: false, label: label('附加着色器', 'Attach shader') },
    { name: 'bundle', type: 'String', default: '', showIf: ['shader', 'true'], label: label('包内资源束路径', 'Bundle path in package') },
    { name: 'shaderName', type: 'String', default: '', showIf: ['shader', 'true'], label: label('着色器名', 'Shader name') },
  ])
  group('Extras', '注释与导出', 'Notes and export', [
    { name: 'caption', type: 'String', default: 'Pulse', label: label('调试 HUD 标题', 'Debug HUD title') },
    { name: 'memo', type: 'LongString', default: '', label: label('谱师笔记', 'Author notes') },
    { name: 'video', type: 'File', fileKind: 'Video', default: '', label: label('随谱导出的视频', 'Export video with chart') },
    { name: 'sidecar', type: 'String', default: '', label: label('可选附带文件（谱面相对路径）', 'Optional chart-relative sidecar') },
  ])
  const event: EventDef = {
    id: packageId, kind: 'action', name: label('节奏条 · 全功能示例', 'Pulse Bars · Showcase'),
    category: 'VisualFx', allowFirstFloor: true, preferredSlot: 1, groups, params,
  }
  return {
    format: 1, graphs: {}, assets: [],
    manifest: {
      schema: 2, packageId, name: label('全功能示例', 'Showcase'), version: '1.0.0', events: [event],
      runtime: { tier: 'hybrid', script: 'script/main.js', assembly: assemblyName(packageId), entryType: 'Showcase.Module' },
      capabilities: {
        required: ['storage.v2', 'runtime.hybrid', 'runtime.stable-floor-order'],
        optional: ['control.arbitrator', 'judgment.interceptor', 'camera.pass-stages', 'editor.structural-ops',
          'editor.ugui-slot', 'export.asset-provider', 'migration.v2'],
      },
      settings: [
        { name: 'telemetry', type: 'Bool', default: false, label: label('显示判定与节奏 HUD', 'Show timing and rhythm HUD') },
        { name: 'duck', type: 'Bool', default: false, label: label('触发时短暂降低音乐音量', 'Briefly duck the song on trigger') },
        { name: 'frameProbe', type: 'Bool', default: false, label: label('使用渲染通道测量分辨率', 'Measure resolution via render pass') },
        { name: 'editorTools', type: 'Bool', default: false, label: label('启用示例编辑器工具', 'Enable sample editor tools') },
      ],
    },
    sources: { 'script/main.js': script, 'native/Showcase.cs': native },
  }
}

const script = String.raw`// PEV 2.1 — each compile, play or editor session owns a separate script.
var active = [], paused = false, boxes = 0, previewTime = 0;
var sway = false, zoom = false, shaderUid = '';
function clamp(value, min, max) { return Math.max(min, Math.min(max, value)); }
function tint(p) { return String(p.color || '42D9BE').replace(/^#/, ''); }
function flash(p) {
  return { plane: 'Foreground', duration: 0.5, ease: p.ease || 'OutQuad',
    startColor: tint(p), endColor: tint(p), startOpacity: 4, endOpacity: 0 };
}
function onCompile(instances) {
  for (var i = 0; i < instances.length; i++) {
    var inst = instances[i], p = inst.params;
    if (!inst.enabled || p.flash !== 'Compile') continue;
    var props = flash(p);
    props.angleOffset = p.angleOffset || 0;
    if (!pev.native.emitCompile(inst.floor, 'Flash', props)) {
      pev.log('Flash batch rejected at tile ' + inst.floor);
      break;
    }
  }
}
function referenceFloor(inst) {
  var p = inst.params, ref = p.reference || [0, 'ThisTile'];
  var f = pev.chart.resolveTargetFloor(inst.floor, ref[1], ref[0]);
  return pev.chart.getTile(f) ? f : inst.floor;
}
function beats(p) { return clamp(p.duration || 4, 0.25, 32); }
function onStart(instances) {
  reset();
  // Prime Jint interop before the first timed frame.
  pev.overlay.setBox("warm", { width: 0, height: 0, alpha: 0 });
  pev.overlay.clearBox("warm");
}
function onTrigger(inst, ctx) {
  if (!inst.enabled) return;
  var p = inst.params, start = ctx.triggerTime;
  var length = pev.chart.beatsToSeconds(beats(p), referenceFloor(inst));
  if (!(length > 0)) length = beats(p) * 60 / (pev.chart.info().baseBpm || 120);
  if (start == null) start = pev.chart.floorToSeconds(inst.floor);
  if (ctx.songPosition >= start + length) return;
  // Reconstruct the sustained effect, never fire an old one-shot again.
  if (!ctx.isStartReplay && p.flash === 'Live' && !pev.native.trigger('Flash', inst.floor, flash(p)))
    pev.log('Live flash rejected at tile ' + inst.floor);
  if (active.length === 4) active.shift();
  active.push({ p: p, start: start, length: length });
}

// Reuse a bounded pool of overlay keys even if the same UID triggers twice.
function trimBoxes(n) {
  while (boxes > n) pev.overlay.clearBox('bar.' + (--boxes));
  boxes = n;
}
function draw(p, t, index, fft, follow) {
  var count = clamp(p.count | 0, 1, 12), center = p.center || [0.5, 0.22], size = p.size || [0.42, 0.15];
  var rect = follow && p.targetUid && pev.decoration.projectViewport(p.targetUid);
  var x = rect ? rect.centerX : center[0], y = rect ? rect.centerY : center[1];
  var step = clamp(size[0], 0.01, 1) / count, height = clamp(size[1], 0.01, 1);
  var fade = clamp(Math.min(t * 12, (1 - t) * 5), 0, 1);
  var color = tint(p), alpha = clamp(p.strength / 5, 0, 1) * fade;
  if (color.length === 8) alpha *= parseInt(color.slice(6), 16) / 255;
  for (var j = 0; j < count; j++) {
    var u = (j + 0.5) / count - 0.5;
    var wave = 0.5 + 0.5 * Math.sin(6.283185 * (t * p.cycles - 1.5 * u));
    var value = fft ? clamp((fft[Math.floor(j * 32 / count)] || 0) * p.gain, 0, 1) : wave;
    pev.overlay.setBox('bar.' + index++, {
      x: x + u * step * count, y: y, width: step * 0.72,
      height: height * (0.08 + 0.92 * value), alpha: alpha * (1 - Math.abs(u)), color: color.slice(0, 6)
    });
  }
  return index;
}
function onUpdate(ctx) {
  if (paused || ctx.paused) return;
  for (var i = active.length - 1; i >= 0; i--)
    if (ctx.songPosition >= active[i].start + active[i].length) active.splice(i, 1);
}
function effects(rotation, override, shader) {
  if (rotation) pev.camera.setDelta(0, 0, clamp(rotation, -1, 1), 1);
  else if (sway) pev.camera.clearDelta();
  sway = !!rotation;
  if (override && !zoom) {
    zoom = pev.controls.set('camera.zoom', 1.015, 0);
    if (zoom && pev.controls.get('camera.zoom') !== 1.015) pev.log('Another zoom has priority');
  } else if (!override && zoom) {
    pev.controls.clear();
    zoom = false;
  }
  var uid = shader ? shader.targetUid : '';
  if (shaderUid && uid !== shaderUid) pev.decoration.clearShader(shaderUid);
  if (shader) pev.decoration.setShader(uid, shader.bundle, shader.shaderName, { _Intensity: 0.25 });
  shaderUid = uid;
}
function onLateUpdate(ctx) {
  if (paused || ctx.paused) return;
  var n = 0, fft, rotation = 0, override = false, shader = null;
  for (var i = 0; i < active.length; i++) {
    var item = active[i], p = item.p, t = (ctx.songPosition - item.start) / item.length;
    if (t < 0 || t >= 1) continue;
    var audio = p.mode === 'Spectrum';
    if (audio && !fft) fft = pev.audio.spectrum(64);
    n = draw(p, t, n, audio && fft, true);
    if (p.camera === 'Add') rotation += Math.sin(t * 12.56637) * (1 - t) * 0.65;
    if (p.camera === 'Override') override = true;
    if (p.shader && p.targetUid && p.bundle && p.shaderName) shader = p;
  }
  trimBoxes(n);
  effects(rotation, override, shader);
}
function onPause(value) { paused = value; }
function reset() {
  active = [];
  paused = false;
  previewTime = 0;
  trimBoxes(0);
  effects(0, false, null);
}
function onRewind(ctx) { reset(); }
function onDispose() { reset(); }

// Preview just one enabled instance. No control, flash or shader writes in the editor.
function onEditorPreview(instances, dt) {
  previewTime += dt;
  for (var i = 0; i < instances.length; i++) {
    var inst = instances[i], p = inst.params;
    if (!inst.enabled || !p.preview) continue;
    var clock = pev.clock(), seconds = previewTime;
    if (clock.started) seconds = clock.songPosition - pev.chart.floorToSeconds(inst.floor)
      - pev.chart.beatsToSeconds((p.angleOffset || 0) / 180, inst.floor);
    var phase = pev.chart.secondsToBeats(seconds, referenceFloor(inst)) / beats(p);
    var t = (phase % 1 + 1) % 1;
    var fft = p.mode === 'Spectrum' && clock.started ? pev.audio.spectrum(64) : null;
    trimBoxes(draw(p, t, 0, fft, false));
    return;
  }
  trimBoxes(0);
}
`

const native = String.raw`using System;
using System.Collections.Generic;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;
using UnityEngine;
using UnityEngine.UI;

namespace Showcase
{
    public sealed class Module : IPevEventModule, IPackageMigrator, IExportAssetProvider
    {
        private IPackageContext package;
        private ICoreServices core;

        // Export can initialize a module without any game services.
        public void Initialize(IPackageContext package, ICoreServices core)
        {
            this.package = package;
            this.core = core;
        }

        public IEventRuntime CreateRuntime(IRuntimeSession session) => new Runtime(package, core, session);
        public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) =>
            package.Settings.GetBool("editorTools") ? new Preview(editor, package) : null;
        public IInspectorWidget CreateInspectorWidget(IEditorHost editor) =>
            package.Settings.GetBool("editorTools") ? new Inspector(editor, core) : null;
        public void Dispose() { package = null; core = null; }

        // The event ID and package ID are identical in this one-event template.
        public bool CanMigrate(string id, string from, string to) =>
            id == package.PackageId && from == "0.9.0" && to == "1.0.0";

        public bool TryMigrate(string id, string from, string to,
            IDictionary<string, object> parameters, out string error)
        {
            if (!CanMigrate(id, from, to)) { error = "Unsupported migration"; return false; }
            if (parameters.TryGetValue("bars", out var oldCount))
            {
                if (!parameters.ContainsKey("count")) parameters["count"] = oldCount;
                parameters.Remove("bars");
            }
            error = null;
            return true;
        }

        // File parameters already travel with the chart. Request only additional files here.
        public IReadOnlyList<ExportAssetRequest> CollectExportAssets(IReadOnlyList<IParamSnapshot> instances)
        {
            var files = new List<ExportAssetRequest>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in instances)
            {
                var path = item.GetString("sidecar").Trim();
                if (path.Length > 0 && seen.Add(path)) files.Add(new ExportAssetRequest(path, required: false));
            }
            return files;
        }
    }

    internal sealed class Runtime : IEventRuntime
    {
        private readonly IPackageContext package;
        private readonly ICoreServices core;
        private readonly IRuntimeSession session;
        private IDisposable hits, judgment, pass, hud, duck;
        private int hitCount, width, height;
        private double? timingMs;
        private double hideAt, restoreAt;
        private bool paused, telemetry, duckEnabled;
        private string caption;

        public Runtime(IPackageContext package, ICoreServices core, IRuntimeSession session)
        {
            this.package = package;
            this.core = core;
            this.session = session;
        }

        public void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances)
        {
            // Only the script emits Flash. Check optional package resources without loading them.
            foreach (var item in instances)
                if (item.Enabled && item.GetBool("shader") && !package.Assets.Exists(item.GetString("bundle")))
                    package.Log.Warn("Missing shader bundle on tile " + item.Floor);
        }

        public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances)
        {
            Reset();
            if (session.IsCompileOnly || instances.Count == 0) return;
            var owner = session.ResourceOwnerId;
            duckEnabled = package.Settings.GetBool("duck");
            telemetry = package.Settings.GetBool("telemetry");
            if (telemetry)
            {
                hits = core.Game.Signals.Subscribe(owner, GameSignalKind.Hit, signal => hitCount++);
                if (core.HasCapability("judgment.interceptor"))
                    judgment = core.Game.Judgment.Register(owner, request => timingMs = request.TimeDiffSeconds * 1000);
            }
            if (package.Settings.GetBool("frameProbe") && core.HasCapability("camera.pass-stages"))
                pass = core.CameraPasses.RegisterPass(new CameraPassDescriptor(owner, "Measure", CameraTargetKind.Main,
                    CameraPassStage.AfterPost), (src, dst, ctx) =>
                    {
                        Graphics.Blit(src, dst);
                        if (width == ctx.Width && height == ctx.Height) return;
                        width = ctx.Width;
                        height = ctx.Height;
                        package.Log.Info("Main camera: " + width + " x " + height);
                    });
        }

        public void OnTrigger(IParamSnapshot instance, TriggerContext ctx)
        {
            if (!instance.Enabled || ctx.IsStartReplay) return;
            if (duckEnabled)
            {
                if (duck == null) duck = core.Audio.RequestSongDuck(session.ResourceOwnerId, 0.9f);
                restoreAt = ctx.SongPositionSeconds + 0.25;
            }
            if (!telemetry) return;
            caption = instance.GetString("caption", "Pulse");
            hideAt = ctx.SongPositionSeconds + 1.5;
        }

        public void OnFrameUpdate(FrameContext ctx)
        {
            if (paused || ctx.IsPaused) return;
            if (duck != null && ctx.SongPositionSeconds >= restoreAt) { duck.Dispose(); duck = null; }
            if (ctx.SongPositionSeconds < hideAt) return;
            caption = null;
            hud?.Dispose();
            hud = null;
        }

        // Take one snapshot per fresh trigger; no UI allocations per frame.
        public void OnLateUpdate(FrameContext ctx)
        {
            if (paused || ctx.IsPaused || caption == null) return;
            var stats = core.Game.PlayState.GetStats();
            var text = caption + "  |  " + ctx.EffectiveBpm.ToString("0.#") + " BPM  |  " +
                hitCount + " hits  |  combo " + stats.Combo;
            if (timingMs.HasValue) text += "  |  " + timingMs.Value.ToString("+0.0;-0.0;0") + " ms";
            if (width > 0) text += "  |  " + width + "x" + height;
            if (core.HasCapability("control.arbitrator") && core.Controls.TryGetEffective(ControlKeys.CameraZoom, out var zoom))
                text += "  |  zoom " + zoom;
            hud?.Dispose();
            hud = core.Game.Mutator.CreateHudText(text, new Vector2(0.5f, 0.87f), 20, Color.white);
            caption = null;
        }

        public void OnPauseChanged(bool value) { paused = value; }
        public void OnRewind(RewindContext ctx) => Reset();
        public void Dispose() => Reset();
        private void Reset()
        {
            duck?.Dispose(); hud?.Dispose(); pass?.Dispose(); judgment?.Dispose(); hits?.Dispose();
            duck = hud = pass = judgment = hits = null;
            hitCount = width = height = 0;
            timingMs = null;
            caption = null;
            hideAt = restoreAt = 0;
            paused = telemetry = duckEnabled = false;
        }
    }

    // Debounce diagnostics while the author edits an incomplete shader reference.
    internal sealed class Preview : IEditorPreviewSession
    {
        private readonly IEditorHost editor;
        private readonly IPackageContext package;
        private IReadOnlyList<IParamSnapshot> instances = Array.Empty<IParamSnapshot>();
        private EventUid selected;
        private float delay = -1;

        public Preview(IEditorHost editor, IPackageContext package)
        {
            this.editor = editor;
            this.package = package;
        }
        public void OnInstancesChanged(IReadOnlyList<IParamSnapshot> items) { instances = items; delay = 0.4f; }
        public void OnSelectionChanged(IReadOnlyList<IParamSnapshot> items)
        {
            selected = items.Count == 1 ? items[0].Uid : default;
            delay = 0.4f;
        }
        public void OnTransactionApplied(EditorTransactionKind kind) { delay = 0.4f; }
        public void OnEditorUpdate(float dt) { if (delay > 0) delay = Mathf.Max(0, delay - dt); }
        public void OnEditorLateUpdate(float dt)
        {
            if (delay != 0 || editor.IsPlayingInEditor) return;
            delay = -1;
            foreach (var item in instances)
            {
                if (item.Uid != selected || !item.Enabled || !item.GetBool("shader")) continue;
                if (string.IsNullOrWhiteSpace(item.GetString("targetUid")) ||
                    string.IsNullOrWhiteSpace(item.GetString("shaderName")) ||
                    !package.Assets.Exists(item.GetString("bundle")))
                    editor.ReportDiagnostic(DiagnosticLevel.Warning, "Check decoration UID, shader name and package bundle.");
            }
        }
        public void Dispose() { instances = Array.Empty<IParamSnapshot>(); }
    }

    internal sealed class Inspector : IInspectorWidget
    {
        private readonly IEditorHost editor;
        private readonly ICoreServices core;
        private IParamMutation selected;
        private Image swatch;

        public Inspector(IEditorHost editor, ICoreServices core) { this.editor = editor; this.core = core; }
        public void OnSelectionChanged(IReadOnlyList<IParamMutation> items)
        {
            selected = items.Count == 1 ? items[0] : null;
            Refresh();
        }
        public void OnTransactionApplied(EditorTransactionKind kind) => Refresh();
        public void MountUnityUi(RectTransform hostContainer)
        {
            if (!core.HasCapability("editor.ugui-slot")) return;
            var bar = new GameObject("Pulse tint", typeof(RectTransform), typeof(Image));
            swatch = bar.GetComponent<Image>();
            swatch.raycastTarget = false;
            swatch.rectTransform.SetParent(hostContainer, false);
            swatch.rectTransform.sizeDelta = new Vector2(0, 10);
            Refresh();
        }
        private void Refresh()
        {
            if (swatch == null) return;
            swatch.enabled = selected != null && selected.IsAlive;
            if (swatch.enabled && ColorUtility.TryParseHtmlString("#" + selected.GetString("color").TrimStart('#'), out var c))
                swatch.color = c;
        }
        public void OnDrawOverlayGui(Rect area)
        {
            var item = selected;
            if (item == null || !item.IsAlive || editor.IsPlayingInEditor) return;
            if (GUI.Button(new Rect(area.x, area.y, 126, 28), "Pulse: +1 bar"))
            {
                using (editor.BeginTransaction("Pulse: change bars"))
                {
                    int next = item.GetInt("count", 9) % 12 + 1;
                    if (!item.TrySet("count", next, out var error)) editor.ReportDiagnostic(DiagnosticLevel.Warning, error);
                }
                editor.NotifyPreviewDirty(item.Uid);
            }
            if (core.HasCapability("editor.structural-ops") &&
                GUI.Button(new Rect(area.x, area.y + 32, 126, 28), "Pulse: duplicate"))
            {
                using (editor.BeginTransaction("Pulse: duplicate"))
                {
                    var copies = editor.DuplicateInstances(new[] { item.Uid });
                    if (copies.Count > 0) editor.SelectInstances(copies);
                }
            }
        }
        public void Dispose()
        {
            if (swatch != null) UnityEngine.Object.Destroy(swatch.gameObject);
            selected = null;
        }
    }
}
`
