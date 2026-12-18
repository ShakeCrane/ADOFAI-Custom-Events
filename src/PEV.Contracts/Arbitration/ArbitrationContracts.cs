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

    /// <summary>Standard runtime control keys natively enforced by PEV.Core's IControlArbitrator.</summary>
    public static class ControlKeys
    {
        /// <summary>Double multiplier [0.05, 20] applied once before judgment interception.</summary>
        public const string JudgeScale = "judge.scale";
        public const string CameraZoom = "camera.zoom";
        public const string HudVisible = "hud.visible";
        /// <summary>Suppress new manual gameplay triggers and releases for each player simulation sample.
        /// Queued inputs, automatic advances, hold rules, raw Unity input and menus remain native.</summary>
        public const string InputLocked = "input.locked";
        public const string PlayerResponsive = "player.responsive";
        public const string NoFail = "gameplay.noFail";
        public const string StrictHolds = "gameplay.strictHolds";
        public const string InfiniteMargin = "gameplay.infiniteMargin";
        public const string HitsoundVolume = "audio.hitsoundVolume";
        public const string AudioMuted = "audio.muted";
    }

    /// <summary>Arbitrates stacked gameplay/control property overrides across multiple .event packages.</summary>
    public interface IControlArbitrator
    {
        /// <summary>Pushes a scoped runtime control override (see <see cref="ControlKeys"/>) rolled back on Dispose/Rewind.</summary>
        IDisposable SetOverride(string ownerId, string key, object value, int priority = 0);
        /// <summary>Highest priority valid request (latest wins ties), not the underlying host field.
        /// Native values are bool, double for JudgeScale, float for CameraZoom [0.05, 20] and HitsoundVolume [0, 1].</summary>
        bool TryGetEffective(string key, out object value);
        void ClearOwner(string ownerId);
    }
}
