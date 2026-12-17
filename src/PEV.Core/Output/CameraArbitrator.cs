using System;
using System.Collections.Generic;
using HarmonyLib;
using PEV.Contracts.Arbitration;
using UnityEngine;

namespace PEV.Output
{
    /// <summary>
    /// Surface 7: Composable camera transform arbitrator.
    /// Hooks scrCamera.Update/LateUpdate deterministically: reverts prior frame deltas before
    /// native camera logic runs, then applies combined additive deltas + ControlKeys.CameraZoom
    /// immediately after scrCamera.LateUpdate so native camera tweens are never pinned or raced.
    /// </summary>
    [DefaultExecutionOrder(30000)]
    internal sealed class CameraArbitratorHost : MonoBehaviour, ICameraArbitrator
    {
        internal static readonly CameraArbitratorFacade Instance = new CameraArbitratorFacade();

        internal sealed class Channel : IDisposable
        {
            internal string OwnerId;
            internal int Priority;
            internal CameraTransformDelta Delta = CameraTransformDelta.Identity;
            internal bool Disposed;

            public void Dispose()
            {
                if (Disposed) return;
                Disposed = true;
                Channels.Remove(this);
            }
        }

        private static readonly List<Channel> Channels = new List<Channel>();
        private static CameraArbitratorHost _runner;

        private static Camera _appliedCamera;
        private static Vector3 _appliedPosOffset;
        private static float _appliedRotOffset;
        private static float _appliedZoomFactor = 1f;

        internal static void EnsureRunner()
        {
            if (_runner != null) return;
            var go = new GameObject("PEV.CameraArbitrator");
            DontDestroyOnLoad(go);
            _runner = go.AddComponent<CameraArbitratorHost>();
        }

        internal static Channel Acquire(string ownerId, int priority)
        {
            EnsureRunner();
            var ch = new Channel { OwnerId = ownerId ?? "", Priority = priority };
            Channels.Add(ch);
            return ch;
        }

        internal static void ClearOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            Channels.RemoveAll(c => string.Equals(c.OwnerId, ownerId, StringComparison.Ordinal));
            RevertApplied();
        }

        internal static void ClearAll()
        {
            Channels.Clear();
            RevertApplied();
        }

        public IDisposable AcquireAdditiveChannel(string ownerId, int priority = 0) => Acquire(ownerId, priority);

        public void SetAdditiveDelta(IDisposable channel, CameraTransformDelta delta)
        {
            if (channel is Channel ch && !ch.Disposed)
                ch.Delta = delta;
        }

        private void LateUpdate()
        {
            // Fallback for scenes without an active scrCamera; when scrCamera is active,
            // its LateUpdate Harmony Postfix applies the exact delta deterministically.
            if (scrCamera.instance == null || !scrCamera.instance.isActiveAndEnabled)
                ApplyCurrent();
        }

        internal static void ApplyCurrent()
        {
            Camera cam = DecorationVisualHostImpl.Instance.MainCamera;
            if (cam != _appliedCamera)
            {
                RevertApplied();
                _appliedCamera = cam;
            }
            if (cam == null) return;

            RevertApplied();
            float controlZoom = Bridge.GameControlArbitratorHost.GetEffectiveCameraZoomMultiplier();
            if (Channels.Count == 0 && Mathf.Abs(controlZoom - 1f) < 1e-5f) return;

            Vector2 pos = Vector2.zero;
            float rot = 0f;
            float zoom = controlZoom;
            for (int i = 0; i < Channels.Count; i++)
            {
                var d = Channels[i].Delta;
                if (IsFinite(d.PositionOffset.x) && IsFinite(d.PositionOffset.y))
                    pos += d.PositionOffset;
                if (IsFinite(d.RotationOffsetDegrees))
                    rot += d.RotationOffsetDegrees;
                if (IsFinite(d.ZoomMultiplier) && d.ZoomMultiplier > 0.05f && d.ZoomMultiplier < 20f)
                    zoom *= d.ZoomMultiplier;
            }

            zoom = Mathf.Clamp(zoom, 0.05f, 20f);
            if (pos.sqrMagnitude < 1e-10f && Mathf.Abs(rot) < 1e-5f && Mathf.Abs(zoom - 1f) < 1e-5f)
                return;

            var tr = cam.transform;
            _appliedCamera = cam;
            _appliedPosOffset = new Vector3(pos.x, pos.y, 0f);
            _appliedRotOffset = rot;
            _appliedZoomFactor = zoom;

            tr.position += _appliedPosOffset;
            if (Mathf.Abs(rot) > 1e-5f)
            {
                var e = tr.eulerAngles;
                tr.eulerAngles = new Vector3(e.x, e.y, e.z + rot);
            }
            if (cam.orthographic && Mathf.Abs(zoom - 1f) > 1e-5f)
                cam.orthographicSize *= zoom;
        }

        internal static void RevertApplied()
        {
            if (_appliedCamera == null)
            {
                _appliedPosOffset = Vector3.zero;
                _appliedRotOffset = 0f;
                _appliedZoomFactor = 1f;
                return;
            }

            if (_appliedPosOffset.sqrMagnitude > 1e-10f)
                _appliedCamera.transform.position -= _appliedPosOffset;
            if (Mathf.Abs(_appliedRotOffset) > 1e-5f)
            {
                var e = _appliedCamera.transform.eulerAngles;
                _appliedCamera.transform.eulerAngles = new Vector3(e.x, e.y, e.z - _appliedRotOffset);
            }
            if (_appliedCamera.orthographic && Mathf.Abs(_appliedZoomFactor - 1f) > 1e-5f && _appliedZoomFactor > 1e-4f)
                _appliedCamera.orthographicSize /= _appliedZoomFactor;

            _appliedPosOffset = Vector3.zero;
            _appliedRotOffset = 0f;
            _appliedZoomFactor = 1f;
        }

        private void OnDisable() => RevertApplied();
        private void OnDestroy() => RevertApplied();

        private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        [HarmonyPatch(typeof(scrCamera), "Update")]
        private static class CameraUpdatePatch
        {
            private static void Prefix() => RevertApplied();
        }

        [HarmonyPatch(typeof(scrCamera), "LateUpdate")]
        private static class CameraLateUpdatePatch
        {
            private static void Prefix() => RevertApplied();
            private static void Postfix() => ApplyCurrent();
        }

        internal sealed class CameraArbitratorFacade : ICameraArbitrator
        {
            public IDisposable AcquireAdditiveChannel(string ownerId, int priority = 0) => Acquire(ownerId, priority);
            public void SetAdditiveDelta(IDisposable channel, CameraTransformDelta delta)
            {
                if (channel is Channel ch && !ch.Disposed) ch.Delta = delta;
            }
        }
    }
}
