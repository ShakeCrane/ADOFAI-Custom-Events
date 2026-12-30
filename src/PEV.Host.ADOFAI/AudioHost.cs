using System;
using System.Collections.Generic;
using HarmonyLib;
using PEV.Contracts.Output;
using UnityEngine;

namespace PEV.Output
{
    /// <summary>
    /// Surface 6 and 7: Audio and DSP host synchronized with ADOFAI's scrConductor.
    /// Exposes accurate song DSP timing, FFT spectrum, managed AudioSource channels, and
    /// scoped multi-event song duck/mute arbitration without clobbering vanilla volume.
    /// </summary>
    internal sealed class AudioHostImpl : IAudioHost
    {
        internal static readonly AudioHostImpl Instance = new AudioHostImpl();

        private sealed class DuckRequest : IDisposable
        {
            internal string OwnerId;
            internal float Gain;
            internal int Priority;
            internal bool Disposed;

            public void Dispose()
            {
                if (Disposed) return;
                Disposed = true;
                if (Ducks.Remove(this)) ApplySongDuck();
            }
        }

        private sealed class ManagedChannel : IManagedAudioChannel
        {
            internal readonly string OwnerId;
            public string Name { get; }
            public AudioSource Source { get; private set; }
            public bool FollowSongPitch { get; set; } = true;
            private GameObject _go;
            private bool _disposed;

            public float Volume
            {
                get => Source != null ? Source.volume : 0f;
                set { if (Source != null) Source.volume = Mathf.Clamp01(value); }
            }

            public float Pitch
            {
                get => Source != null ? Source.pitch : 1f;
                set { if (Source != null) Source.pitch = Mathf.Clamp(value, -3f, 3f); }
            }

            public bool Mute
            {
                get => Source != null && Source.mute;
                set { if (Source != null) Source.mute = value; }
            }

            internal ManagedChannel(string ownerId, string name)
            {
                OwnerId = ownerId ?? "";
                Name = name ?? "channel";
                _go = new GameObject($"PEV.Audio.{OwnerId}.{Name}");
                UnityEngine.Object.DontDestroyOnLoad(_go);
                Source = _go.AddComponent<AudioSource>();
                Source.playOnAwake = false;
                Source.spatialBlend = 0f;
            }

            public void SyncToSongTime(double clipTimeSeconds, double maxDriftSeconds = 0.06)
            {
                if (_disposed || Source == null || Source.clip == null) return;
                float len = Source.clip.length;
                if (len <= 0f) return;

                if (FollowSongPitch) Source.pitch = Instance.EffectivePitch;

                if (Instance.IsPaused || !Instance.IsSongPlaying || clipTimeSeconds < 0 || clipTimeSeconds >= len)
                {
                    if (Source.isPlaying) Source.Pause();
                    return;
                }

                if (!Source.isPlaying)
                {
                    Source.time = Mathf.Clamp((float)clipTimeSeconds, 0f, Mathf.Max(0f, len - 0.01f));
                    Source.Play();
                    return;
                }

                double drift = Math.Abs(Source.time - clipTimeSeconds);
                if (drift > Math.Max(0.01, maxDriftSeconds))
                    Source.time = Mathf.Clamp((float)clipTimeSeconds, 0f, Mathf.Max(0f, len - 0.01f));
            }

            private bool _pausedByHost;

            internal void Pause()
            {
                if (!_disposed && Source != null && Source.isPlaying)
                {
                    Source.Pause();
                    _pausedByHost = true;
                }
            }

            internal void Resume()
            {
                if (!_disposed && _pausedByHost && Source != null)
                {
                    _pausedByHost = false;
                    Source.UnPause();
                }
            }

            internal void Rewind()
            {
                _pausedByHost = false;
                if (!_disposed && Source != null)
                {
                    Source.Stop();
                    if (Source.clip != null) Source.time = 0f;
                }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                Channels.Remove(this);
                if (Source != null) { Source.Stop(); Source = null; }
                if (_go != null) { UnityEngine.Object.Destroy(_go); _go = null; }
            }
        }

        private static readonly List<ManagedChannel> Channels = new List<ManagedChannel>();
        private static readonly List<DuckRequest> Ducks = new List<DuckRequest>();
        private static AudioSource _baseVolumeSource;
        private static SongVolume _volume;
        private static SongDuckRunner _runner;

        private static scrConductor Conductor => ADOBase.conductor;

        public double SongDspZeroTime => Conductor != null ? Conductor.dspTimeSongPosZero : 0.0;
        public double CurrentDspTime => AudioSettings.dspTime;
        public double SongPositionSeconds => Conductor != null ? Conductor.songposition_minusi : 0.0;
        public float EffectivePitch => Conductor?.song != null ? Conductor.song.pitch : 1f;
        public bool IsSongPlaying => Conductor?.song != null && Conductor.song.isPlaying;
        public bool IsPaused
        {
            get
            {
                var ctrl = ADOBase.controller;
                return ctrl != null && ctrl.paused;
            }
        }

        public void GetSongSpectrum(float[] samples, FFTWindow window = FFTWindow.BlackmanHarris)
        {
            if (samples == null || samples.Length == 0) return;
            var song = Conductor?.song;
            if (song != null && song.isPlaying)
            {
                try { song.GetSpectrumData(samples, 0, window); return; }
                catch { }
            }
            Array.Clear(samples, 0, samples.Length);
        }

        public IManagedAudioChannel CreateChannel(string ownerId, string channelName)
        {
            var ch = new ManagedChannel(ownerId, channelName);
            Channels.Add(ch);
            return ch;
        }

        public IDisposable RequestSongDuck(string ownerId, float gainMultiplier, int priority = 0)
        {
            if (float.IsNaN(gainMultiplier) || float.IsInfinity(gainMultiplier))
                throw new ArgumentOutOfRangeException(nameof(gainMultiplier));
            var req = new DuckRequest
            {
                OwnerId = ownerId ?? "",
                Gain = Mathf.Clamp01(gainMultiplier),
                Priority = priority
            };
            EnsureRunner();
            Ducks.Add(req);
            ApplySongDuck();
            return req;
        }

        internal static void OnPauseAll()
        {
            foreach (var ch in Channels) ch.Pause();
        }

        internal static void OnResumeAll()
        {
            foreach (var ch in Channels) ch.Resume();
        }

        internal static void OnRewindOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            foreach (var ch in Channels)
                if (string.Equals(ch.OwnerId, ownerId, StringComparison.Ordinal)) ch.Rewind();
            // A rewind keeps the session and its duck handles alive. A playback
            // exit disposes them via ClearOwner instead.
            foreach (var duck in Ducks)
                if (string.Equals(duck.OwnerId, ownerId, StringComparison.Ordinal))
                {
                    ApplySongDuck();
                    break;
                }
        }

        internal static void ClearOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            foreach (var ch in Channels.ToArray())
                if (string.Equals(ch.OwnerId, ownerId, StringComparison.Ordinal)) ch.Dispose();
            int removed = Ducks.RemoveAll(d =>
            {
                if (!string.Equals(d.OwnerId, ownerId, StringComparison.Ordinal)) return false;
                d.Disposed = true;
                return true;
            });
            if (removed != 0) ApplySongDuck();
        }

        internal static void ClearAll()
        {
            foreach (var ch in Channels.ToArray()) ch.Dispose();
            foreach (var d in Ducks) d.Disposed = true;
            Ducks.Clear();
            ApplySongDuck();
        }

        // Never infer a baseline by dividing (gain can be zero). A host write
        // between two samples, or immediately before Dispose, supersedes ours.
        internal struct SongVolume
        {
            private bool _applied;
            private float _native, _last;

            internal float Apply(float current, float gain)
            {
                if (!_applied || current != _last) _native = current;
                _applied = true;
                return _last = _native * gain;
            }

            internal float Release(float current)
            {
                float result = _applied && current == _last ? _native : current;
                _applied = false;
                return result;
            }
        }

        private static void EnsureRunner()
        {
            if (_runner != null) return;
            var go = new GameObject("PEV.SongDuck");
            UnityEngine.Object.DontDestroyOnLoad(go);
            _runner = go.AddComponent<SongDuckRunner>();
        }

        private static void ApplySongDuck()
        {
            if (Ducks.Count == 0)
            {
                RestoreBaseVolume();
                if (!ReferenceEquals(_runner, null) && _runner != null)
                {
                    _runner.enabled = false;
                    UnityEngine.Object.Destroy(_runner.gameObject);
                }
                _runner = null;
                return;
            }
            var song = Conductor?.song;
            if (!ReferenceEquals(song, _baseVolumeSource)) RestoreBaseVolume();
            if (song == null) return;
            _baseVolumeSource = song;
            float gain = 1f;
            foreach (var request in Ducks) gain = Math.Min(gain, request.Gain);
            float current = song.volume;
            float next = _volume.Apply(current, gain);
            if (next != current) song.volume = next;
        }

        private static void RestoreBaseVolume()
        {
            var song = _baseVolumeSource;
            _baseVolumeSource = null;
            if (!ReferenceEquals(song, null) && song != null)
            {
                float current = song.volume;
                float next = _volume.Release(current);
                if (current != next) song.volume = next;
            }
            _volume = default;
        }

        [DefaultExecutionOrder(30000)]
        private sealed class SongDuckRunner : MonoBehaviour
        {
            // Pick up new sources, music start coroutines and native volume tweens.
            private void LateUpdate() => ApplySongDuck();
        }

        // Native code snapshots the volume at Start and DuckSongStart. Checkpoint
        // writes can coincide with our last value (especially during a full mute).
        [HarmonyPatch]
        private static class NativeSongVolumePatch
        {
            private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(scrConductor), "Start");
                yield return AccessTools.Method(typeof(scrConductor), "SetupConductorWithLevelData");
                yield return AccessTools.Method(typeof(scrConductor), "DuckSongStart");
                yield return AccessTools.Method(typeof(scrConductor), "DuckSongStop");
                yield return AccessTools.Method(typeof(scrController), "Checkpoint_Update");
                yield return AccessTools.Method(typeof(scrController), "Checkpoint_Exit");
            }

            private static void Prefix()
            {
                if (Ducks.Count != 0) RestoreBaseVolume();
            }

            private static void Finalizer()
            {
                if (Ducks.Count != 0) ApplySongDuck();
            }
        }
    }
}
