using System;
using System.Collections.Generic;
using PEV.Contracts.Output;
using UnityEngine;
using UnityEngine.UI;

namespace PEV.Output
{
    /// <summary>
    /// Surface 6: Generic screen-space overlay canvas host.
    /// Provides clean sorting-order canvases destroyed deterministically on chart unload.
    /// </summary>
    internal sealed class OverlayHostImpl : IOverlayHost
    {
        internal static readonly OverlayHostImpl Instance = new OverlayHostImpl();

        private static readonly Dictionary<int, Canvas> Canvases = new Dictionary<int, Canvas>();
        private static readonly List<(string OwnerId, GameObject Root)> OwnedRoots = new List<(string, GameObject)>();

        public Canvas GetOrCreateCanvas(int sortingOrder)
        {
            if (Canvases.TryGetValue(sortingOrder, out var existing) && existing != null)
                return existing;

            var go = new GameObject($"PEV.OverlayCanvas.{sortingOrder}");
            UnityEngine.Object.DontDestroyOnLoad(go);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = sortingOrder;
            var scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            Canvases[sortingOrder] = canvas;
            return canvas;
        }

        public GameObject CreateOverlayRoot(string ownerId, string name, int sortingOrder)
        {
            PruneDestroyed();
            var canvas = GetOrCreateCanvas(sortingOrder);
            var go = new GameObject(string.IsNullOrEmpty(name) ? "OverlayRoot" : name);
            var rt = go.AddComponent<RectTransform>();
            rt.SetParent(canvas.transform, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
            OwnedRoots.Add((ownerId ?? "", go));
            return go;
        }

        private static void PruneDestroyed()
        {
            OwnedRoots.RemoveAll(item => item.Root == null);
        }

        internal static void ClearOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            for (int i = OwnedRoots.Count - 1; i >= 0; i--)
            {
                if (!string.Equals(OwnedRoots[i].OwnerId, ownerId, StringComparison.Ordinal)) continue;
                if (OwnedRoots[i].Root != null) UnityEngine.Object.Destroy(OwnedRoots[i].Root);
                OwnedRoots.RemoveAt(i);
            }
        }

        internal static void ClearAll()
        {
            foreach (var item in OwnedRoots)
                if (item.Root != null) UnityEngine.Object.Destroy(item.Root);
            OwnedRoots.Clear();

            foreach (var c in Canvases.Values)
                if (c != null) UnityEngine.Object.Destroy(c.gameObject);
            Canvases.Clear();
        }
    }
}
