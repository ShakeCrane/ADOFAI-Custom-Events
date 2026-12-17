using System;
using System.Collections.Generic;
using PEV.Contracts.Output;
using UnityEngine;

namespace PEV.Output
{
    /// <summary>
    /// Surface 6 & 7: Audio & DSP host synchronized with ADOFAI's scrConductor.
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
                Ducks.Remove(this);
                ApplySongDuck();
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
                    Source.time = 0f;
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
        private static float _baseSongVolume = 1f;

        private static scrConductor Conductor => ADOBase.conductor;

        public double SongDspZeroTime => Conductor != null ? Conductor.dspTimeSongPosZero : 0.0;
        public double CurrentDspTime => AudioSettings.dspTime;
        public double SongPositionSeconds => Conductor != null ? Conductor.songposition_minusv : 0.0;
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
            var req = new DuckRequest
            {
                OwnerId = ownerId ?? "",
                Gain = Mathf.Clamp01(gainMultiplier),
                Priority = priority
            };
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

        internal static void OnRewindAll()
        {
            foreach (var ch in Channels) ch.Rewind();
            ApplySongDuck();
        }

        internal static void ClearOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            foreach (var ch in Channels.ToArray())
                if (string.Equals(ch.OwnerId, ownerId, StringComparison.Ordinal)) ch.Dispose();
            Ducks.RemoveAll(d => string.Equals(d.OwnerId, ownerId, StringComparison.Ordinal));
            ApplySongDuck();
        }

        internal static void ClearAll()
        {
            foreach (var ch in Channels.ToArray()) ch.Dispose();
            Channels.Clear();
            Ducks.Clear();
            RestoreBaseVolume();
        }

        private static void ApplySongDuck()
        {
            var song = Conductor?.song;
            if (song == null) return;
            if (_baseVolumeSource != null && !ReferenceEquals(_baseVolumeSource, song))
                RestoreBaseVolume();

            if (Ducks.Count == 0)
            {
                RestoreBaseVolume();
                return;
            }
            if (_baseVolumeSource == null)
            {
                _baseVolumeSource = song;
                _baseSongVolume = song.volume;
            }
            float minGain = 1f;
            for (int i = 0; i < Ducks.Count; i++)
                if (Ducks[i].Gain < minGain) minGain = Ducks[i].Gain;
            song.volume = Mathf.Clamp01(_baseSongVolume * minGain);
        }

        private static void RestoreBaseVolume()
        {
            if (_baseVolumeSource == null) return;
            try { _baseVolumeSource.volume = _baseSongVolume; } catch { }
            _baseVolumeSource = null;
        }
    }
}
