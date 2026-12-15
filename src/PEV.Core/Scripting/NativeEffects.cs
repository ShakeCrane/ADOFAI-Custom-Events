using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace PEV.Scripting
{
    /// <summary>
    /// Small self-contained effects. These are deliberately not the game's ffx components:
    /// those expect the LevelEvent pipeline to hand them a scrPlanet and are tied to
    /// vanilla event scheduling. P1 needs effects that an arbitrary script can drive.
    /// </summary>
    public static class NativeEffects
    {
        public static bool Flash(Dictionary<string, object> args, out string error)
        {
            error = null;
            try
            {
                Color color = ParseColor(args, "color", Color.white);
                float duration = Mathf.Clamp(ParseFloat(args, "duration", 0.3f), 0.0001f, 3600f);
                float alpha = Mathf.Clamp01(ParseFloat(args, "alpha", 0.6f));

                var go = EffectCanvas.CreateObject("PEV.Flash");
                var sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = SolidSprite.White;
                sr.sortingOrder = short.MaxValue;

                AlignFlashToCamera(go);

                var ticker = go.AddComponent<EffectTicker>();
                ticker.Scope = args != null && args.TryGetValue("__instance", out var scope) ? scope?.ToString() : null;
                ticker.Begin(duration, p =>
                {
                    if (go == null || sr == null) return;
                    AlignFlashToCamera(go);
                    var c = color;
                    c.a = Mathf.Lerp(alpha, 0f, p);
                    sr.color = c;
                }, () => { if (go != null) UnityEngine.Object.Destroy(go); });
                return true;
            }
            catch (Exception e)
            {
                error = "flash failed: " + e.Message;
                return false;
            }
        }

        private static void AlignFlashToCamera(GameObject go)
        {
            var cam = GameCamera.Current;
            if (cam == null) return;
            float depth = Mathf.Max(0.5f, cam.nearClipPlane + 0.05f);
            go.transform.position = cam.transform.position + cam.transform.forward * depth;
            go.transform.rotation = cam.transform.rotation;

            float halfH = cam.orthographic
                ? cam.orthographicSize
                : Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * depth;
            float halfW = halfH * cam.aspect;
            go.transform.localScale = new Vector3(halfW * 2f + 1f, halfH * 2f + 1f, 1f);
        }

        public static bool Shake(Dictionary<string, object> args, out string error)
        {
            error = null;
            try
            {
                float strength = Mathf.Clamp(ParseFloat(args, "strength", 0.2f), 0f, 100f);
                float duration = Mathf.Clamp(ParseFloat(args, "duration", 0.4f), 0.0001f, 3600f);

                var cam = GameCamera.Current;
                if (cam == null) { error = "no main camera"; return false; }

                var host = cam.gameObject.GetComponent<ShakeHost>();
                if (host == null) host = cam.gameObject.AddComponent<ShakeHost>();
                string scope = args != null && args.TryGetValue("__instance", out var owner) ? owner?.ToString() : null;
                host.Play(strength, duration, scope);
                return true;
            }
            catch (Exception e)
            {
                error = "shake failed: " + e.Message;
                return false;
            }
        }

        private static float ParseFloat(Dictionary<string, object> args, string key, float fallback)
        {
            if (args != null && args.TryGetValue(key, out var v) && v != null)
            {
                try
                {
                    float parsed = Convert.ToSingle(v, CultureInfo.InvariantCulture);
                    if (!float.IsNaN(parsed) && !float.IsInfinity(parsed)) return parsed;
                }
                catch { }
            }
            return fallback;
        }

        private static Color ParseColor(Dictionary<string, object> args, string key, Color fallback)
        {
            if (args == null || !args.TryGetValue(key, out var v) || v == null) return fallback;
            string s = v.ToString();
            if (ColorUtility.TryParseHtmlString(s.StartsWith("#") ? s : "#" + s, out var c)) return c;
            return fallback;
        }
    }

    /// <summary>Drives a per-frame callback with a normalized 0..1 progress.</summary>
    public class EffectTicker : MonoBehaviour
    {
        private float _duration;
        private double _started;
        private bool _useConductorClock;
        public string Scope;
        private Action<float> _onTick;
        private Action _onDone;
        private bool _running;

        public void Begin(float duration, Action<float> onTick, Action onDone)
        {
            _duration = float.IsNaN(duration) || float.IsInfinity(duration)
                ? 0.0001f
                : Mathf.Clamp(duration, 0.0001f, 3600f);
            _useConductorClock = scrConductor.instance != null;
            _started = CurrentClock(_useConductorClock);
            _onTick = onTick;
            _onDone = onDone;
            _running = true;
            _onTick?.Invoke(0f);
        }

        private static double CurrentClock(bool preferConductor)
        {
            if (preferConductor && scrConductor.instance != null)
            {
                double t = scrConductor.instance.songposition_minusi;
                if (!double.IsNaN(t) && !double.IsInfinity(t)) return t;
            }
            return Time.unscaledTime;
        }

        private void Update()
        {
            if (!_running) return;
            if (_useConductorClock && scrConductor.instance == null)
            {
                _running = false;
                try { _onDone?.Invoke(); } catch { }
                return;
            }
            float p = Mathf.Clamp01((float)(CurrentClock(_useConductorClock) - _started) / _duration);
            try { _onTick?.Invoke(p); } catch { }
            if (p >= 1f)
            {
                _running = false;
                try { _onDone?.Invoke(); } catch { }
            }
        }
    }

    /// <summary>Camera shake that applies a temporary offset and cleanly removes it without pinning camera motion.</summary>
    public class ShakeHost : MonoBehaviour
    {
        private static readonly HashSet<ShakeHost> ActiveHosts = new HashSet<ShakeHost>();

        private Vector3 _appliedOffset;
        private bool _active;
        private bool _useConductorClock;
        private double _started;
        private float _duration;
        private float _strength;
        public string Scope { get; private set; }

        internal static void StopAll()
        {
            var copy = new List<ShakeHost>(ActiveHosts);
            ActiveHosts.Clear();
            foreach (var host in copy)
                if (host != null) host.Stop();
        }

        internal static void StopScope(string scope)
        {
            if (string.IsNullOrEmpty(scope)) return;
            var copy = new List<ShakeHost>(ActiveHosts);
            foreach (var host in copy)
                if (host != null && host.Scope == scope) host.Stop();
        }

        public void Play(float strength, float duration, string scope = null)
        {
            RemoveAppliedOffset();
            _active = true;
            _strength = float.IsNaN(strength) || float.IsInfinity(strength) ? 0f : Mathf.Clamp(strength, 0f, 100f);
            Scope = scope;
            _duration = float.IsNaN(duration) || float.IsInfinity(duration)
                ? 0.0001f
                : Mathf.Clamp(duration, 0.0001f, 3600f);
            _useConductorClock = scrConductor.instance != null;
            _started = CurrentClock();
            ActiveHosts.Add(this);
        }

        private double CurrentClock()
        {
            if (_useConductorClock && scrConductor.instance != null)
            {
                double t = scrConductor.instance.songposition_minusi;
                if (!double.IsNaN(t) && !double.IsInfinity(t)) return t;
            }
            return Time.unscaledTime;
        }

        private void RemoveAppliedOffset()
        {
            if (_appliedOffset != Vector3.zero)
            {
                transform.localPosition -= _appliedOffset;
                _appliedOffset = Vector3.zero;
            }
        }

        private void LateUpdate()
        {
            if (!_active) return;
            RemoveAppliedOffset();
            if (_useConductorClock && scrConductor.instance == null)
            {
                Stop();
                return;
            }
            float elapsed = (float)(CurrentClock() - _started);
            if (elapsed >= 0f && elapsed < _duration)
            {
                float falloff = 1f - elapsed / _duration;
                var offset = new Vector2(Mathf.Sin(elapsed * 173f), Mathf.Sin(elapsed * 211f)) * (_strength * falloff);
                _appliedOffset = new Vector3(offset.x, offset.y, 0f);
                transform.localPosition += _appliedOffset;
            }
            else Stop();
        }

        public void Stop()
        {
            RemoveAppliedOffset();
            _active = false;
            _duration = 0f;
            Scope = null;
            ActiveHosts.Remove(this);
        }

        private void OnDisable() => Stop();
        private void OnDestroy() => ActiveHosts.Remove(this);
    }

    /// <summary>A 1x1 white sprite, created once on demand.</summary>
    public static class SolidSprite
    {
        private static Sprite _white;

        public static Sprite White
        {
            get
            {
                if (_white == null)
                {
                    var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                    tex.SetPixel(0, 0, Color.white);
                    tex.Apply();
                    _white = Sprite.Create(tex, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f), 1f);
                    _white.name = "PEV.Solid";
                }
                return _white;
            }
        }
    }
}
