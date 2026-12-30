using System;

namespace PEV.Host.ADOFAI
{
    /// <summary>Stable host-side classification of a native ADOFAI decoration object.</summary>
    public enum DecorationKind
    {
        Unknown = 0,
        Image = 1,
        Text = 2,
        Particle = 3,
        Object = 4,
        Prefab = 5
    }

    /// <summary>
    /// Stable mirror of ADOFAI r150's MaskingType values. The numeric values are identical to
    /// the game enum so conversions at the adapter boundary are deliberately lossless.
    /// </summary>
    public enum MaskingType
    {
        None = 0,
        Mask = 1,
        VisibleInsideMask = 2,
        VisibleOutsideMask = 3
    }

    /// <summary>Stable mirror of ADOFAI r150's DecorationBlendMode values (ordinal values match).</summary>
    public enum DecorationBlendMode
    {
        None = 0,
        Screen = 1,
        LinearDodge = 2,
        Overlay = 3,
        SoftLight = 4,
        Difference = 5,
        Multiply = 6
    }

    /// <summary>Native hitbox activation mode on scrDecoration.hitbox.</summary>
    public enum HitboxMode
    {
        None = 0,
        Kill = 1,
        Event = 2
    }

    /// <summary>Native collider geometry selected by the failHitboxType/hitboxType path.</summary>
    public enum HitboxColliderShape
    {
        Box = 0,
        Circle = 1,
        Capsule = 2
    }

    /// <summary>Native decor-space placement mode mirrored by scrDecoration.placementType.</summary>
    public enum DecorationPlacement
    {
        Tile = 0,
        Global = 1,
        RedPlanet = 2,
        BluePlanet = 3,
        GreenPlanet = 4,
        Camera = 5,
        CameraAspect = 6,
        LastPosition = 7
    }

    /// <summary>Stable mirror of FontName values used by AddText.</summary>
    public enum TextFont
    {
        Default = 0,
        Arial = 1,
        ComicSansMS = 2,
        CourierNew = 3,
        Georgia = 4,
        Impact = 5,
        TimesNewRoman = 6
    }

    /// <summary>Native hitbox target scope (scrDecoration.hitboxDetectTarget).</summary>
    public enum HitboxDetectTarget
    {
        Planet = 0,
        Decoration = 1
    }

    /// <summary>Native hitbox planet target selector.</summary>
    public enum HitboxTargetPlanet
    {
        Any = 0,
        Center = 1,
        Orbiting = 2
    }

    /// <summary>Native hitbox trigger behavior.</summary>
    public enum HitboxTriggerType
    {
        Once = 0,
        PerTouch = 1,
        Repeat = 2
    }
}
