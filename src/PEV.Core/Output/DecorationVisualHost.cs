using System;
using ADOFAI;
using PEV.Contracts.Output;
using PEV.Contracts.Storage;
using PEV.Storage;
using UnityEngine;

namespace PEV.Output
{
    /// <summary>
    /// Surface 6: Pure visual handle bridge to native AddDecoration GameObjects.
    /// Knows zero shader, media, or rendering semantics.
    /// </summary>
    internal sealed class DecorationVisualHostImpl : IDecorationVisualHost
    {
        internal static readonly DecorationVisualHostImpl Instance = new DecorationVisualHostImpl();

        public Camera MainCamera
        {
            get
            {
                var cam = scrCamera.instance != null ? scrCamera.instance.camobj : null;
                return cam != null ? cam : Camera.main;
            }
        }

        public Camera UiCamera
        {
            get
            {
                var cams = Camera.allCameras;
                for (int i = 0; i < cams.Length; i++)
                {
                    var c = cams[i];
                    if (c != null && c.isActiveAndEnabled && c.name.IndexOf("UI", StringComparison.OrdinalIgnoreCase) >= 0)
                        return c;
                }
                return null;
            }
        }

        public bool TryGetVisual(EventUid uid, out DecorationVisualHandle handle)
        {
            handle = default;
            if (!uid.IsValid) return false;
            var mgr = scrDecorationManager.instance;
            if (mgr == null || mgr.allDecorations == null) return false;

            foreach (var deco in mgr.allDecorations)
            {
                if (deco == null || deco.sourceLevelEvent == null) continue;
                if (!LevelStorage.TryGetData(deco.sourceLevelEvent, out var data)) continue;
                if (!string.Equals(data.Uid, uid.Value, StringComparison.Ordinal)) continue;

                var go = deco.gameObject;
                var tr = deco.transform;
                var sr = NativeSprite(deco);
                int sortingLayer = sr != null ? sr.sortingLayerID : 0;
                int sortingOrder = sr != null ? sr.sortingOrder : 0;
                Color tint = sr != null ? sr.color : Color.white;
                float opacity = deco.opacity;
                int depth = 0;
                try { depth = deco.sourceLevelEvent != null ? deco.sourceLevelEvent.GetInt("depth") : 0; } catch { }
                bool active = go != null && go.activeInHierarchy;
                bool visible = IsVisible(deco, sr);

                handle = new DecorationVisualHandle(
                    uid, go, tr, sr, sortingLayer, sortingOrder, depth, active, visible, tint, opacity);
                return true;
            }
            return false;
        }

        internal static SpriteRenderer NativeSprite(scrDecoration deco) =>
            deco is scrVisualDecoration visual ? visual.spriteRenderer : deco.GetComponent<SpriteRenderer>();

        internal static bool IsVisible(scrDecoration deco, SpriteRenderer renderer)
        {
            if (!deco.gameObject.activeInHierarchy || !deco.GetVisible()) return false;
            // A mask uses its SpriteMask instead of the (deliberately disabled) sprite renderer.
            if (!(deco is scrVisualDecoration visual && visual.isMask()))
            {
                if (!(deco.opacity > 0f)) return false;
                if (renderer != null && (!renderer.enabled || !renderer.gameObject.activeInHierarchy)) return false;
            }
            var scale = deco.transform.lossyScale;
            return Mathf.Abs(scale.x) > 1e-5f && Mathf.Abs(scale.y) > 1e-5f;
        }

        public bool TryProjectViewportRect(EventUid uid, Camera camera, out Rect viewportRect)
        {
            viewportRect = default;
            if (camera == null) camera = MainCamera;
            if (camera == null || !TryGetVisual(uid, out var h) || h.Transform == null || !h.IsVisible)
                return false;

            var tr = h.Transform;
            Vector3 c = tr.position;
            Vector3 right = tr.right * (0.5f * Mathf.Abs(tr.lossyScale.x));
            Vector3 up = tr.up * (0.5f * Mathf.Abs(tr.lossyScale.y));

            Vector3 p0 = camera.WorldToViewportPoint(c - right - up);
            Vector3 p1 = camera.WorldToViewportPoint(c + right - up);
            Vector3 p2 = camera.WorldToViewportPoint(c - right + up);
            Vector3 p3 = camera.WorldToViewportPoint(c + right + up);

            float minX = Mathf.Min(Mathf.Min(p0.x, p1.x), Mathf.Min(p2.x, p3.x));
            float maxX = Mathf.Max(Mathf.Max(p0.x, p1.x), Mathf.Max(p2.x, p3.x));
            float minY = Mathf.Min(Mathf.Min(p0.y, p1.y), Mathf.Min(p2.y, p3.y));
            float maxY = Mathf.Max(Mathf.Max(p0.y, p1.y), Mathf.Max(p2.y, p3.y));

            if (maxX <= 0f || minX >= 1f || maxY <= 0f || minY >= 1f) return false;
            viewportRect = Rect.MinMaxRect(
                Mathf.Clamp01(minX), Mathf.Clamp01(minY),
                Mathf.Clamp01(maxX), Mathf.Clamp01(maxY));
            return viewportRect.width > 1e-4f && viewportRect.height > 1e-4f;
        }
    }
}
