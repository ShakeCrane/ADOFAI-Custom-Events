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
                if (Channels.Remove(this)) Refresh();
            }
        }

        private static readonly List<Channel> Channels = new List<Channel>();
        private static CameraArbitratorHost _runner;

        private static Camera _appliedCamera;
        private static Vector3 _nativePosition, _lastPosition;
        private static Quaternion _nativeRotation, _lastRotation;
        private static float _nativeSize, _lastSize;
        private static float _controlZoom = 1f;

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
            int removed = Channels.RemoveAll(c =>
            {
                if (!string.Equals(c.OwnerId, ownerId, StringComparison.Ordinal)) return false;
                c.Disposed = true;
                return true;
            });
            if (removed != 0) Refresh();
        }

        internal static void ClearAll()
        {
            foreach (var channel in Channels) channel.Disposed = true;
            Channels.Clear();
            _controlZoom = 1f;
            Refresh();
        }

        internal static void SyncZoom(float zoom)
        {
            if (zoom == _controlZoom && (zoom == 1f || _runner != null)) return;
            _controlZoom = zoom;
            Refresh();
        }

        private static void Refresh()
        {
            if (Channels.Count != 0 || _controlZoom != 1f)
            {
                EnsureRunner();
                if (_appliedCamera != null) ApplyCurrent();
                return;
            }
            RevertApplied();
            var runner = _runner;
            _runner = null;
            if (runner == null) return;
            runner.enabled = false;
            Destroy(runner.gameObject);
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
            RevertApplied();
            if (Channels.Count == 0 && _controlZoom == 1f) return;
            Camera cam = DecorationVisualHostImpl.Instance.MainCamera;
            if (cam == null) return;

            Vector2 pos = Vector2.zero;
            float rot = 0f;
            float zoom = _controlZoom;
            for (int i = 0; i < Channels.Count; i++)
            {
                var d = Channels[i].Delta;
                if (IsFinite(d.PositionOffset.x) && IsFinite(d.PositionOffset.y))
                    pos += d.PositionOffset;
                if (IsFinite(d.RotationOffsetDegrees))
                    rot += d.RotationOffsetDegrees;
                if (IsFinite(d.ZoomMultiplier) && d.ZoomMultiplier >= 0.05f && d.ZoomMultiplier <= 20f)
                    zoom *= d.ZoomMultiplier;
            }

            if (!IsFinite(pos.x) || !IsFinite(pos.y)) pos = Vector2.zero;
            if (!IsFinite(rot)) rot = 0f;
            zoom = Mathf.Clamp(zoom, 0.05f, 20f);
            if (pos.sqrMagnitude < 1e-10f && Mathf.Abs(rot) < 1e-5f && Mathf.Abs(zoom - 1f) < 1e-5f)
                return;

            var tr = cam.transform;
            _appliedCamera = cam;
            _nativePosition = tr.position;
            _nativeRotation = tr.rotation;
            _nativeSize = cam.orthographicSize;
            if (pos.sqrMagnitude > 1e-10f) tr.position += new Vector3(pos.x, pos.y, 0f);
            if (Mathf.Abs(rot) > 1e-5f)
            {
                var e = tr.eulerAngles;
                tr.eulerAngles = new Vector3(e.x, e.y, e.z + rot);
            }
            if (cam.orthographic && Mathf.Abs(zoom - 1f) > 1e-5f)
                cam.orthographicSize *= zoom;
            _lastPosition = tr.position;
            _lastRotation = tr.rotation;
            _lastSize = cam.orthographicSize;
        }

        internal static void RevertApplied()
        {
            var cam = _appliedCamera;
            _appliedCamera = null;
            if (cam == null) return;
            // A native write since our last frame supersedes that field's original value.
            var tr = cam.transform;
            if (!_nativePosition.Equals(_lastPosition) && tr.position.Equals(_lastPosition)) tr.position = _nativePosition;
            if (!_nativeRotation.Equals(_lastRotation) && tr.rotation.Equals(_lastRotation)) tr.rotation = _nativeRotation;
            if (_nativeSize != _lastSize && cam.orthographicSize == _lastSize) cam.orthographicSize = _nativeSize;
        }

        private void OnDisable()
        {
            if (ReferenceEquals(this, _runner)) RevertApplied();
        }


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
