using System;
using System.Collections.Generic;
using System.IO;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;
using PEV.EventSDK.Visual;
using UnityEngine;
using UnityEngine.Video;

namespace PEV.Events.Video
{
    /// <summary>
    /// Full 100%-parity self-contained Video decoration .event module.
    /// Supports Fit/Fill/Stretch layout scaling, clip trim/loop/holdEnd, 0-100% volume & mute,
    /// zero-delay DSP pause & hysteresis drift sync, editor preview frame, and transparent FFmpeg
    /// remux/transcode fallback for MKV/FLV/TS/OGV/incompatible codecs. Zero code in PEV.Core.
    /// </summary>
    public sealed class VideoModule : IPevEventModule, IExportAssetProvider
    {
        // Resource limits: per-surface render textures are downscaled to the pixel cap, the
        // process-wide RT count/estimated bytes are bounded, and each session owns at most
        // MaxVideoEntriesPerSession video surfaces (player + quad + optional RT).
        internal const int MaxRenderTexturePixels = 3840 * 2160; // 8,294,400 px (4K UHD); larger sources are downscaled
        internal const int MaxRenderTextureInstances = 8;
        internal const long MaxRenderTextureBytes = 128L * 1024 * 1024; // estimated RGBA32 bytes across live video RTs
        internal const int MaxVideoEntriesPerSession = 16;

        internal static void FitRenderTextureSize(int width, int height, out int fittedWidth, out int fittedHeight)
        {
            int w = Math.Max(16, width);
            int h = Math.Max(16, height);
            long pixels = (long)w * h;
            if (pixels <= MaxRenderTexturePixels) { fittedWidth = w; fittedHeight = h; return; }
            double scale = Math.Sqrt((double)MaxRenderTexturePixels / pixels);
            fittedWidth = Math.Max(16, (int)Math.Floor(w * scale));
            fittedHeight = Math.Max(16, (int)Math.Floor(h * scale));
            while ((long)fittedWidth * fittedHeight > MaxRenderTexturePixels && (fittedWidth > 16 || fittedHeight > 16))
            {
                if (fittedWidth >= fittedHeight && fittedWidth > 16) fittedWidth--;
                else if (fittedHeight > 16) fittedHeight--;
                else break;
            }
        }

        /// <summary>Process-wide budget for video RenderTextures (instances and estimated bytes).</summary>
        internal static class VideoRenderTextureBudget
        {
            private static readonly object Sync = new object();
            private static int _instances;
            private static long _bytes;

            internal static int Instances { get { lock (Sync) return _instances; } }
            internal static long Bytes { get { lock (Sync) return _bytes; } }

            internal static bool TryReserve(int width, int height)
            {
                long bytes = (long)Math.Max(1, width) * Math.Max(1, height) * 4L;
                lock (Sync)
                {
                    if (_instances + 1 > MaxRenderTextureInstances) return false;
                    if (_bytes + bytes > MaxRenderTextureBytes) return false;
                    _instances++;
                    _bytes += bytes;
                    return true;
                }
            }

            internal static void Release(int width, int height)
            {
                long bytes = (long)Math.Max(1, width) * Math.Max(1, height) * 4L;
                lock (Sync)
                {
                    if (_instances > 0) _instances--;
                    _bytes = Math.Max(0, _bytes - bytes);
                }
            }

            internal static void ResetForTests()
            {
                lock (Sync) { _instances = 0; _bytes = 0; }
            }
        }

        private IPackageContext _pkg;
        private ICoreServices _core;
        private VideoMediaConverter _converter;

        public void Initialize(IPackageContext package, ICoreServices core)
        {
            _pkg = package;
            _core = core;
            _converter = new VideoMediaConverter(package);
        }

        public IEventRuntime CreateRuntime(IRuntimeSession session) =>
            (session != null && session.IsCompileOnly)
                ? null
                : new VideoSessionDriver(this, editorPreview: false, ownerId: session?.ResourceOwnerId ?? _pkg.PackageId);

        public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) =>
            new VideoSessionDriver(this, editorPreview: true, ownerId: editor?.ResourceOwnerId ?? _pkg.PackageId);
        public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => null;

        public IReadOnlyList<ExportAssetRequest> CollectExportAssets(IReadOnlyList<IParamSnapshot> instances)
        {
            var list = new List<ExportAssetRequest>();
            if (instances == null) return list;
            foreach (var inst in instances)
            {
                string file = inst?.GetString("file", "");
                if (string.IsNullOrWhiteSpace(file)) file = inst?.GetString("videoFile", "");
                if (!string.IsNullOrWhiteSpace(file))
                    list.Add(new ExportAssetRequest(file.Trim(), required: true));
            }
            return list;
        }

        public void Dispose()
        {
            _converter?.Dispose();
            _converter = null;
        }

        private sealed class VideoSurfaceEntry : IDisposable
        {
            internal readonly EventUid Uid;
            internal string OriginalFile;
            internal long OriginalStampTicks;
            internal long OriginalLength;
            internal string ActiveFile;
            internal VideoMediaConverter.ConversionState PendingConversion;
            internal bool TriedTranscodeFallback;

            internal GameObject HostGo;
            internal GameObject Quad;
            internal MeshRenderer Renderer;
            internal Material Material;
            internal VideoPlayer Player;
            internal RenderTexture TargetRt;
            internal bool RtReserved;
            internal int RtWidth, RtHeight;
            internal IManagedAudioChannel AudioChannel;
            internal bool Prepared;

            internal double StartSec;
            internal double TrimStart;
            internal double TrimEnd;
            internal float Speed;
            internal bool Loop;
            internal bool HoldEnd;
            internal string Mode; // Fit, Fill, Stretch
            internal float Volume01;
            internal bool Muted;

            private readonly VideoModule _mod;
            private readonly bool _editorPreview;
            private readonly string _ownerId;

            internal VideoSurfaceEntry(EventUid uid, VideoModule mod, bool editorPreview, string ownerId)
            {
                Uid = uid;
                _mod = mod;
                _editorPreview = editorPreview;
                _ownerId = ownerId;
            }

            internal void OpenSource(string originalPath)
            {
                OriginalFile = originalPath;
                try
                {
                    var fi = new FileInfo(originalPath);
                    OriginalStampTicks = fi.Exists ? fi.LastWriteTimeUtc.Ticks : 0L;
                    OriginalLength = fi.Exists ? fi.Length : 0L;
                }
                catch { OriginalStampTicks = 0L; OriginalLength = 0L; }
                TriedTranscodeFallback = false;
                if (VideoMediaConverter.NeedsPreConversion(originalPath))
                {
                    PendingConversion = _mod._converter.EnsureConverted(originalPath, forceTranscode: false);
                    return;
                }
                BuildPlayer(originalPath);
            }

            internal void PollConversion()
            {
                if (PendingConversion == null || !PendingConversion.Done) return;
                var job = PendingConversion;
                PendingConversion = null;
                if (job.Failed || string.IsNullOrEmpty(job.TargetPath))
                {
                    _mod._pkg.Log.Warn($"video conversion failed ({Path.GetFileName(OriginalFile)}): {job.Error}");
                    return;
                }
                BuildPlayer(job.TargetPath);
            }

            private void BuildPlayer(string playablePath)
            {
                DisposePlayerOnly();
                ActiveFile = playablePath;
                Prepared = false;

                HostGo = new GameObject("PEV.VideoPlayer." + Uid.Value);
                UnityEngine.Object.DontDestroyOnLoad(HostGo);
                Player = HostGo.AddComponent<VideoPlayer>();
                Player.playOnAwake = false;
                Player.source = VideoSource.Url;
                Player.url = new Uri(Path.GetFullPath(playablePath)).AbsoluteUri;
                Player.renderMode = VideoRenderMode.RenderTexture;
                Player.skipOnDrop = true;
                Player.waitForFirstFrame = true;

                if (!_editorPreview && !Muted && Volume01 > 0.001f)
                {
                    AudioChannel = _mod._core.Audio.CreateChannel(_ownerId, "vid_" + Uid.Value);
                    AudioChannel.FollowSongPitch = false;
                    AudioChannel.Volume = Volume01;
                    Player.audioOutputMode = VideoAudioOutputMode.AudioSource;
                    Player.EnableAudioTrack(0, true);
                    Player.SetTargetAudioSource(0, AudioChannel.Source);
                }
                else
                {
                    Player.audioOutputMode = VideoAudioOutputMode.None;
                }

                Shader unlit = Shader.Find("Unlit/Transparent") ?? Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Texture");
                Material = new Material(unlit);
                Quad = QuadVisualHelpers.CreateQuad("PEV.VideoQuad." + Uid.Value, Material, out Renderer);
                UnityEngine.Object.DontDestroyOnLoad(Quad);
                Quad.SetActive(false);

                Player.prepareCompleted += OnPrepared;
                Player.errorReceived += OnError;
                Player.Prepare();
            }

            private void OnPrepared(VideoPlayer vp)
            {
                int sourceW = Math.Max(16, (int)vp.width);
                int sourceH = Math.Max(16, (int)vp.height);
                FitRenderTextureSize(sourceW, sourceH, out int w, out int h);
                if (w != sourceW || h != sourceH)
                    try { _mod._pkg.Log?.Info($"video source {sourceW}x{sourceH} exceeds the render-texture pixel budget; using {w}x{h}"); } catch { }
                if (TargetRt == null || !RtReserved || RtWidth != w || RtHeight != h)
                {
                    ReleaseRtReservation();
                    if (!VideoRenderTextureBudget.TryReserve(w, h))
                    {
                        try
                        {
                            _mod._pkg.Log?.Warn($"video render-texture budget reached ({VideoRenderTextureBudget.Instances}/{MaxRenderTextureInstances} instances, " +
                                                $"{VideoRenderTextureBudget.Bytes}/{MaxRenderTextureBytes} estimated bytes); surface rejected");
                        }
                        catch { }
                        return;
                    }
                    RtReserved = true;
                    RtWidth = w;
                    RtHeight = h;
                    TargetRt = QuadVisualHelpers.EnsureRenderTexture(TargetRt, w, h, RenderTextureFormat.ARGB32, enableRandomWrite: false);
                    if (TargetRt == null)
                    {
                        ReleaseRtReservation();
                        return;
                    }
                }
                vp.targetTexture = TargetRt;
                Material.mainTexture = TargetRt;
                Prepared = true;
            }

            private void ReleaseRtReservation()
            {
                if (!RtReserved) return;
                RtReserved = false;
                VideoRenderTextureBudget.Release(RtWidth, RtHeight);
            }

            private void OnError(VideoPlayer vp, string message)
            {
                if (TriedTranscodeFallback || string.IsNullOrEmpty(OriginalFile)) return;
                TriedTranscodeFallback = true;
                _mod._pkg.Log.Info($"native playback error ({message}); triggering FFmpeg transcode fallback");
                PendingConversion = _mod._converter.EnsureConverted(OriginalFile, forceTranscode: true);
            }

            private void DisposePlayerOnly()
            {
                if (Player != null)
                {
                    Player.prepareCompleted -= OnPrepared;
                    Player.errorReceived -= OnError;
                    Player.Stop();
                    Player.targetTexture = null;
                    Player = null;
                }
                AudioChannel?.Dispose(); AudioChannel = null;
                ReleaseRtReservation();
                if (TargetRt != null) { TargetRt.Release(); UnityEngine.Object.Destroy(TargetRt); TargetRt = null; }
                if (Quad != null) { UnityEngine.Object.Destroy(Quad); Quad = null; }
                if (Material != null) { UnityEngine.Object.Destroy(Material); Material = null; }
                if (HostGo != null) { UnityEngine.Object.Destroy(HostGo); HostGo = null; }
                Prepared = false;
            }

            public void Dispose()
            {
                PendingConversion = null;
                DisposePlayerOnly();
            }
        }

        private sealed class VideoSessionDriver : IEventRuntime, IEditorPreviewSession
        {
            private readonly VideoModule _mod;
            private readonly bool _editorPreview;
            private readonly string _ownerId;
            private readonly Dictionary<string, VideoSurfaceEntry> _entries = new Dictionary<string, VideoSurfaceEntry>(StringComparer.Ordinal);
            private bool _entryLimitLogged;

            internal VideoSessionDriver(VideoModule mod, bool editorPreview, string ownerId)
            {
                _mod = mod;
                _editorPreview = editorPreview;
                _ownerId = ownerId;
            }

            public void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances) { }
            public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances) => SyncInstances(instances);
            public void OnTrigger(IParamSnapshot instance, TriggerContext ctx) { }
            public void OnFrameUpdate(FrameContext ctx) => Step(ctx.SongPositionSeconds, ctx.EffectivePitch, ctx.IsPaused);
            public void OnLateUpdate(FrameContext ctx) => SyncTransforms();

            public void OnPauseChanged(bool paused)
            {
                foreach (var e in _entries.Values)
                {
                    if (e.Player == null || !e.Prepared) continue;
                    if (paused && e.Player.isPlaying) e.Player.Pause();
                }
            }

            public void OnRewind(RewindContext ctx)
            {
                foreach (var e in _entries.Values)
                {
                    if (e.Player != null && e.Player.isPlaying) e.Player.Pause();
                    if (e.Quad != null) e.Quad.SetActive(false);
                }
            }

            public void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances) => SyncInstances(instances);
            public void OnSelectionChanged(IReadOnlyList<IParamSnapshot> selection) { }
            public void OnTransactionApplied(EditorTransactionKind kind) { }
            public void OnEditorUpdate(float dt) => StepPreview();
            public void OnEditorLateUpdate(float dt) => SyncTransforms();

            private void SyncInstances(IReadOnlyList<IParamSnapshot> instances)
            {
                var alive = new HashSet<string>(StringComparer.Ordinal);
                if (instances != null)
                {
                    foreach (var inst in instances)
                    {
                        if (inst == null || !inst.Enabled || inst.Kind != EventKind.Decoration) continue;
                        string rel = inst.GetString("file", "");
                        string full = _mod._pkg.ResolveChartFile(rel);
                        if (string.IsNullOrEmpty(full) || !File.Exists(full)) continue;

                        string key = inst.Uid.Value;
                        alive.Add(key);

                        long stamp = 0L, len = 0L;
                        try { var fi = new FileInfo(full); stamp = fi.LastWriteTimeUtc.Ticks; len = fi.Length; } catch { }
                        bool known = _entries.TryGetValue(key, out var entry);
                        if (!known ||
                            !string.Equals(entry.OriginalFile, full, StringComparison.OrdinalIgnoreCase) ||
                            entry.OriginalStampTicks != stamp || entry.OriginalLength != len)
                        {
                            if (!known && _entries.Count >= VideoModule.MaxVideoEntriesPerSession)
                            {
                                if (!_entryLimitLogged)
                                {
                                    _entryLimitLogged = true;
                                    try { _mod._pkg.Log?.Warn($"video instance limit ({VideoModule.MaxVideoEntriesPerSession}) reached; extra video surfaces skipped"); } catch { }
                                }
                                continue;
                            }
                            entry?.Dispose();
                            entry = new VideoSurfaceEntry(inst.Uid, _mod, _editorPreview, _ownerId);
                            ApplyParams(entry, inst);
                            entry.OpenSource(full);
                            _entries[key] = entry;
                        }
                        else
                        {
                            ApplyParams(entry, inst);
                        }
                    }
                }

                foreach (var k in new List<string>(_entries.Keys))
                {
                    if (!alive.Contains(k))
                    {
                        _entries[k].Dispose();
                        _entries.Remove(k);
                    }
                }
            }

            private void ApplyParams(VideoSurfaceEntry e, IParamSnapshot inst)
            {
                double startBeats = inst.GetDouble("start", 0.0);
                e.StartSec = _mod._core.Game.Chart.BeatsToSeconds(startBeats, inst.Floor ?? 0);
                e.TrimStart = Math.Max(0.0, inst.GetDouble("trimStart", 0.0));
                e.TrimEnd = Math.Max(0.0, inst.GetDouble("trimEnd", 0.0));
                e.Speed = Mathf.Clamp(inst.GetFloat("speed", 1f), 0.05f, 8f);
                e.Loop = inst.GetBool("loop", false);
                e.HoldEnd = inst.GetBool("holdEnd", true);
                e.Mode = inst.GetString("mode", "Fit");
                e.Volume01 = Mathf.Clamp01(inst.GetFloat("volume", 100f) / 100f);
                e.Muted = inst.GetBool("muted", true);
                if (e.AudioChannel != null)
                {
                    e.AudioChannel.Mute = _editorPreview || e.Muted;
                    e.AudioChannel.Volume = e.Volume01;
                }
                else if (!_editorPreview && !e.Muted && e.Volume01 > 0.001f && e.Player != null)
                {
                    // Un-muting after the player was built must still produce sound: attach the
                    // managed channel late instead of requiring a chart re-open.
                    e.AudioChannel = _mod._core.Audio.CreateChannel(_ownerId, "vid_" + inst.Uid.Value);
                    e.AudioChannel.FollowSongPitch = false;
                    e.AudioChannel.Volume = e.Volume01;
                    e.Player.audioOutputMode = VideoAudioOutputMode.AudioSource;
                    e.Player.EnableAudioTrack(0, true);
                    e.Player.SetTargetAudioSource(0, e.AudioChannel.Source);
                }
            }

            private void StepPreview()
            {
                foreach (var e in _entries.Values)
                {
                    e.PollConversion();
                    if (!e.Prepared || e.Player == null) continue;
                    double target = Math.Max(0.0, Math.Min(e.TrimStart, Math.Max(0.0, e.Player.length - 0.02)));
                    if (Math.Abs(e.Player.time - target) > 0.05) e.Player.time = target;
                    if (e.Player.isPlaying) e.Player.Pause();
                    if (e.Quad != null) e.Quad.SetActive(true);
                }
            }

            private void Step(double songPos, float pitch, bool paused)
            {
                foreach (var e in _entries.Values)
                {
                    e.PollConversion();
                    if (!e.Prepared || e.Player == null) continue;
                    double clipLen = Math.Max(0.0, e.Player.length);
                    double effectiveEnd = (e.TrimEnd > e.TrimStart && e.TrimEnd < clipLen) ? e.TrimEnd : clipLen;
                    double window = Math.Max(0.01, effectiveEnd - e.TrimStart);

                    double rel = (songPos - e.StartSec) * e.Speed;
                    if (rel < 0.0)
                    {
                        if (e.Player.isPlaying) e.Player.Pause();
                        if (e.Quad != null) e.Quad.SetActive(false);
                        continue;
                    }

                    bool pastEnd = !e.Loop && rel >= window;
                    if (pastEnd)
                    {
                        if (e.Player.isPlaying) e.Player.Pause();
                        if (e.HoldEnd)
                        {
                            double last = Math.Max(e.TrimStart, effectiveEnd - 0.02);
                            if (Math.Abs(e.Player.time - last) > 0.08) e.Player.time = last;
                            if (e.Quad != null) e.Quad.SetActive(true);
                        }
                        else if (e.Quad != null)
                        {
                            e.Quad.SetActive(false);
                        }
                        continue;
                    }

                    double targetTime = e.TrimStart + (e.Loop ? (rel % window) : rel);
                    e.Player.playbackSpeed = Mathf.Clamp(e.Speed * Math.Max(0.05f, pitch), 0.05f, 8f);

                    if (paused)
                    {
                        if (e.Player.isPlaying) e.Player.Pause();
                    }
                    else
                    {
                        if (!e.Player.isPlaying)
                        {
                            e.Player.time = targetTime;
                            e.Player.Play();
                        }
                        else if (Math.Abs(e.Player.time - targetTime) > 0.12)
                        {
                            e.Player.time = targetTime;
                        }
                    }

                    if (e.Quad != null) e.Quad.SetActive(true);
                }
            }

            private void SyncTransforms()
            {
                foreach (var e in _entries.Values)
                {
                    if (e.Quad == null || !e.Quad.activeSelf) continue;
                    if (!_mod._core.DecorationVisuals.TryGetVisual(e.Uid, out var vis) || !vis.IsVisible)
                    {
                        e.Quad.transform.localScale = Vector3.zero;
                        continue;
                    }

                    // Parent to the native child transform (as NoiseField does) so pivotOffset and
                    // the vanilla decoration pivot are honored; the root pivot can differ.
                    Transform baseTr = vis.NativeRenderer != null ? vis.NativeRenderer.transform : vis.Transform;
                    e.Quad.transform.SetParent(baseTr, worldPositionStays: false);
                    e.Quad.transform.localPosition = Vector3.zero;
                    e.Quad.transform.localRotation = Quaternion.identity;

                    float vidAspect = e.TargetRt != null && e.TargetRt.height > 0 ? (float)e.TargetRt.width / e.TargetRt.height : 16f / 9f;
                    float boxAspect = Mathf.Abs(baseTr.lossyScale.y) > 1e-4f
                        ? Mathf.Abs(baseTr.lossyScale.x / baseTr.lossyScale.y)
                        : 1f;

                    Vector2 uvScale = Vector2.one;
                    Vector2 uvOffset = Vector2.zero;
                    Vector3 quadScale = Vector3.one;

                    if (string.Equals(e.Mode, "Fit", StringComparison.OrdinalIgnoreCase))
                    {
                        if (vidAspect > boxAspect)
                            quadScale = new Vector3(1f, boxAspect / vidAspect, 1f);
                        else
                            quadScale = new Vector3(vidAspect / boxAspect, 1f, 1f);
                    }
                    else if (string.Equals(e.Mode, "Fill", StringComparison.OrdinalIgnoreCase))
                    {
                        if (vidAspect > boxAspect)
                        {
                            float sx = boxAspect / vidAspect;
                            uvScale = new Vector2(sx, 1f);
                            uvOffset = new Vector2((1f - sx) * 0.5f, 0f);
                        }
                        else
                        {
                            float sy = vidAspect / boxAspect;
                            uvScale = new Vector2(1f, sy);
                            uvOffset = new Vector2(0f, (1f - sy) * 0.5f);
                        }
                    }

                    e.Quad.transform.localScale = quadScale;
                    if (e.Renderer != null)
                    {
                        e.Renderer.sortingLayerID = vis.SortingLayerId;
                        e.Renderer.sortingOrder = vis.SortingOrder;
                    }
                    if (e.Material != null)
                    {
                        e.Material.mainTextureScale = uvScale;
                        e.Material.mainTextureOffset = uvOffset;
                        var col = vis.Tint;
                        col.a = vis.Opacity;
                        e.Material.color = col;
                    }
                }
            }

            public void Dispose()
            {
                foreach (var e in _entries.Values) e.Dispose();
                _entries.Clear();
            }
        }
    }
}
