using System;
using UnityEngine;

namespace PEV.Contracts.Arbitration
{
    /// <summary>Composable additive/multiplicative camera contribution applied without pinning the native camera.</summary>
    public struct CameraTransformDelta
    {
        public Vector2 PositionOffset;
        public float RotationOffsetDegrees;
        public float ZoomMultiplier;

        public static CameraTransformDelta Identity => new CameraTransformDelta
        {
            PositionOffset = Vector2.zero,
            RotationOffsetDegrees = 0f,
            ZoomMultiplier = 1f
        };
    }

    /// <summary>Arbitrates concurrent camera contributions across multiple .event packages.</summary>
    public interface ICameraArbitrator
    {
        /// <summary>Sets or updates an additive camera delta owned by one handle. Automatically cleared on Dispose/Rewind.</summary>
        IDisposable AcquireAdditiveChannel(string ownerId, int priority = 0);
        void SetAdditiveDelta(IDisposable channel, CameraTransformDelta delta);
    }

    /// <summary>Arbitrates stacked gameplay/control property overrides across multiple .event packages.</summary>
    public interface IControlArbitrator
    {
        /// <summary>Pushes a scoped runtime control override (e.g. "judge.scale", "camera.zoom", "hud.visible") rolled back on Dispose/Rewind.</summary>
        IDisposable SetOverride(string ownerId, string key, object value, int priority = 0);
        bool TryGetEffective(string key, out object value);
        void ClearOwner(string ownerId);
    }
}
