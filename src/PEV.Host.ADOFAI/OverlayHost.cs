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

        private static void Retire(GameObject go)
        {
            if (go == null) return;
            go.SetActive(false); // Destroy runs at frame end; stop drawing now.
            UnityEngine.Object.Destroy(go);
        }

        internal static void ReleaseRoot(GameObject root)
        {
            if (OwnedRoots.RemoveAll(item => ReferenceEquals(item.Root, root)) != 0) Retire(root);
        }

        internal static void ClearOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            // OnDisable can release other roots. Unlink the batch before callbacks.
            var removed = OwnedRoots.FindAll(item => string.Equals(item.OwnerId, ownerId, StringComparison.Ordinal));
            OwnedRoots.RemoveAll(item => string.Equals(item.OwnerId, ownerId, StringComparison.Ordinal));
            foreach (var item in removed) Retire(item.Root);
        }

        internal static void ClearAll()
        {
            var roots = OwnedRoots.ToArray();
            var canvases = new List<Canvas>(Canvases.Values);
            OwnedRoots.Clear();
            Canvases.Clear();
            foreach (var item in roots) Retire(item.Root);
            foreach (var canvas in canvases)
                if (canvas != null) Retire(canvas.gameObject);
        }
    }
}
