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
    /// Self-contained Video decoration .event module.
    /// Owns UnityEngine.Video.VideoPlayer, RenderTexture surfaces, clip trim/loop/hold-last-frame,
    /// DSP clock sync, and scoped song-duck arbitration via PEV.Contracts. Zero code in PEV.Core.
    /// </summary>
    public sealed class VideoModule : IPevEventModule
    {
        private IPackageContext _pkg;
        private ICoreServices _core;

        public void Initialize(IPackageContext package, ICoreServices core)
        {
            _pkg = package;
            _core = core;
        }

        public IEventRuntime CreateRuntime(IRuntimeSession session) => new VideoSessionDriver(this, editorPreview: false);
        public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) => new VideoSessionDriver(this, editorPreview: true);
        public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => null;
        public void Dispose() { }

        private sealed class VideoSurfaceEntry : IDisposable
        {
            internal readonly EventUid Uid;
            internal string ResolvedFile;
            internal GameObject HostGo;
            internal GameObject Quad;
            internal MeshRenderer Renderer;
            internal Material Material;
            internal VideoPlayer Player;
            internal RenderTexture TargetRt;
            internal IManagedAudioChannel AudioChannel;
            internal bool Prepared;
            internal double StartSec;
            internal double TrimStart;
            internal double TrimEnd;
            internal float Speed;
            internal bool Loop;
            internal bool HoldLastFrame;
            internal float Volume;
            internal bool MuteSong;

            internal VideoSurfaceEntry(EventUid uid) { Uid = uid; }

            internal void Build(string filePath, IAudioHost audio, string ownerId)
            {
                ResolvedFile = filePath;
                HostGo = new GameObject("PEV.VideoPlayer." + Uid.Value);
                UnityEngine.Object.DontDestroyOnLoad(HostGo);
                Player = HostGo.AddComponent<VideoPlayer>();
                Player.playOnAwake = false;
                Player.source = VideoSource.Url;
                Player.url = new Uri(Path.GetFullPath(filePath)).AbsoluteUri;
                Player.renderMode = VideoRenderMode.RenderTexture;
                Player.skipOnDrop = true;
                Player.waitForFirstFrame = true;

                if (Volume > 0.001f)
                {
                    AudioChannel = audio.CreateChannel(ownerId, "vid_" + Uid.Value);
                    AudioChannel.FollowSongPitch = false;
                    AudioChannel.Volume = Volume;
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
                Player.Prepare();
            }

            private void OnPrepared(VideoPlayer vp)
            {
                int w = Math.Max(16, (int)vp.width);
                int h = Math.Max(16, (int)vp.height);
                TargetRt = QuadVisualHelpers.EnsureRenderTexture(TargetRt, w, h, RenderTextureFormat.ARGB32, enableRandomWrite: false);
                vp.targetTexture = TargetRt;
                Material.mainTexture = TargetRt;
                Prepared = true;
            }

            public void Dispose()
            {
                if (Player != null)
                {
                    Player.prepareCompleted -= OnPrepared;
                    Player.Stop();
                    Player.targetTexture = null;
                    Player = null;
                }
                AudioChannel?.Dispose();
                AudioChannel = null;
                if (TargetRt != null) { TargetRt.Release(); UnityEngine.Object.Destroy(TargetRt); TargetRt = null; }
                if (Quad != null) { UnityEngine.Object.Destroy(Quad); Quad = null; }
                if (Material != null) { UnityEngine.Object.Destroy(Material); Material = null; }
                if (HostGo != null) { UnityEngine.Object.Destroy(HostGo); HostGo = null; }
            }
        }

        private sealed class VideoSessionDriver : IEventRuntime, IEditorPreviewSession
        {
            private readonly VideoModule _mod;
            private readonly bool _editorPreview;
            private readonly Dictionary<string, VideoSurfaceEntry> _entries = new Dictionary<string, VideoSurfaceEntry>(StringComparer.Ordinal);
            private IDisposable _songDuck;

            internal VideoSessionDriver(VideoModule mod, bool editorPreview)
            {
                _mod = mod;
                _editorPreview = editorPreview;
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
                ReleaseDuck();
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

                        if (!_entries.TryGetValue(key, out var entry) || !string.Equals(entry.ResolvedFile, full, StringComparison.OrdinalIgnoreCase))
                        {
                            entry?.Dispose();
                            entry = new VideoSurfaceEntry(inst.Uid);
                            ApplyParams(entry, inst);
                            entry.Build(full, _mod._core.Audio, _mod._pkg.PackageId);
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
                e.HoldLastFrame = inst.GetBool("holdLastFrame", false);
                e.Volume = _editorPreview ? 0f : Mathf.Clamp01(inst.GetFloat("volume", 0f));
                e.MuteSong = !_editorPreview && inst.GetBool("muteSong", false);
                if (e.AudioChannel != null) e.AudioChannel.Volume = e.Volume;
            }

            private void StepPreview()
            {
                foreach (var e in _entries.Values)
                {
                    if (!e.Prepared || e.Player == null) continue;
                    double target = Math.Max(0.0, Math.Min(e.TrimStart, Math.Max(0.0, e.Player.length - 0.02)));
                    if (Math.Abs(e.Player.time - target) > 0.05) e.Player.time = target;
                    if (e.Player.isPlaying) e.Player.Pause();
                    if (e.Quad != null) e.Quad.SetActive(true);
                }
            }

            private void Step(double songPos, float pitch, bool paused)
            {
                bool needDuck = false;
                foreach (var e in _entries.Values)
                {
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
                        if (e.HoldLastFrame)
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

                    if (e.MuteSong) needDuck = true;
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

                if (needDuck && _songDuck == null)
                    _songDuck = _mod._core.Audio.RequestSongDuck(_mod._pkg.PackageId, 0f, priority: 10);
                else if (!needDuck)
                    ReleaseDuck();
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
                    e.Quad.transform.SetParent(vis.Transform, worldPositionStays: false);
                    e.Quad.transform.localPosition = Vector3.zero;
                    e.Quad.transform.localRotation = Quaternion.identity;
                    float aspect = e.TargetRt != null && e.TargetRt.height > 0 ? (float)e.TargetRt.width / e.TargetRt.height : 16f / 9f;
                    e.Quad.transform.localScale = new Vector3(aspect, 1f, 1f);
                    if (e.Renderer != null)
                    {
                        e.Renderer.sortingLayerID = vis.SortingLayerId;
                        e.Renderer.sortingOrder = vis.SortingOrder;
                    }
                    if (e.Material != null)
                    {
                        var col = vis.Tint;
                        col.a = vis.Opacity;
                        e.Material.color = col;
                    }
                }
            }

            private void ReleaseDuck()
            {
                _songDuck?.Dispose();
                _songDuck = null;
            }

            public void Dispose()
            {
                ReleaseDuck();
                foreach (var e in _entries.Values) e.Dispose();
                _entries.Clear();
            }
        }
    }
}
