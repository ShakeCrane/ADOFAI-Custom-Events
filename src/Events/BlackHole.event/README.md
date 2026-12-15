# Black Hole

A decoration-backed gravitational lens for A Dance of Fire and Ice.

## Placement and native controls

Place **Black Hole** from the decoration event list. Its position, scale, rotation, depth, opacity, color and Tag remain ordinary ADOFAI decoration properties.

- At 100% native scale the carrier occupies a 4?3-tile base region; the smaller half-dimension defines the outer lens radius (1.5 tiles by default).
- The native decoration color controls the photon-ring color.
- The native Tag remains a real Tag, so `MoveDecorations` can move matching black holes.
- The custom parameters are stored in the existing PEV decoration carrier payload, not in Tag.

## Parameters

| Parameter | Meaning |
|---|---|
| Gravitational Lensing | Strength of the background refraction |
| Radius Scale | Lens radius relative to the decoration's smaller dimension |
| Event Horizon | Radius of the opaque black core |
| Photon Ring Width | Thickness of the bright ring |
| Accretion Glow | Brightness of the ring and halo |
| Lensing Falloff | How quickly refraction weakens toward the edge |

## Rendering model

The field is composited at the decoration's native sorting layer and order. Unity's GrabPass captures the already-drawn scene at that point; the compute pass creates a per-pixel radial displacement field; the package shader re-samples and composites the captured scene. Decorations drawn later are not part of that capture and remain unaffected.

The event is entirely package-owned. It does not add fields to native ADOFAI events or change the Core project.
