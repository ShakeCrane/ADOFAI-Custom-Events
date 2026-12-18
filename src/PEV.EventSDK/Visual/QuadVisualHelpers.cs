using System;
using UnityEngine;

namespace PEV.EventSDK.Visual
{
    /// <summary>Pure 4-vertex quad mesh and camera-aligned layer compositor helpers outside PEV.Core.</summary>
    public static class QuadVisualHelpers
    {
        private static Mesh _unitQuad;

        public static Mesh UnitQuad
        {
            get
            {
                if (_unitQuad != null) return _unitQuad;
                _unitQuad = new Mesh { name = "PEV.SDK.UnitQuad", hideFlags = HideFlags.HideAndDontSave };
                _unitQuad.vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f),
                    new Vector3( 0.5f, -0.5f, 0f),
                    new Vector3(-0.5f,  0.5f, 0f),
                    new Vector3( 0.5f,  0.5f, 0f)
                };
                _unitQuad.uv = new[]
                {
                    new Vector2(0f, 0f), new Vector2(1f, 0f),
                    new Vector2(0f, 1f), new Vector2(1f, 1f)
                };
                _unitQuad.triangles = new[] { 0, 2, 1, 2, 3, 1 };
                _unitQuad.RecalculateBounds();
                return _unitQuad;
            }
        }

        public static GameObject CreateQuad(string name, Material material, out MeshRenderer renderer)
        {
            var go = new GameObject(name);
            var mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = UnitQuad;
            renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            return go;
        }

        /// <summary>Positions a fullscreen world quad aligned to the camera frustum; hides by zero scale + SetActive(false).</summary>
        public static void SyncFullscreenQuad(GameObject quad, MeshRenderer renderer, Camera camera, int sortingLayerId, int sortingOrder, bool visible)
        {
            if (quad == null || renderer == null) return;
            if (!visible || camera == null)
            {
                quad.transform.localScale = Vector3.zero;
                if (quad.activeSelf) quad.SetActive(false);
                return;
            }

            if (!quad.activeSelf) quad.SetActive(true);
            float h = camera.orthographic
                ? camera.orthographicSize * 2f
                : 2f * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad) * 10f;
            float w = h * Mathf.Max(0.1f, camera.aspect);

            var camTr = camera.transform;
            quad.transform.position = camTr.position + camTr.forward * (camera.orthographic ? 5f : 10f);
            quad.transform.rotation = camTr.rotation;
            quad.transform.localScale = new Vector3(w, h, 1f);
            renderer.sortingLayerID = sortingLayerId;
            renderer.sortingOrder = sortingOrder;
        }

        public static RenderTexture EnsureRenderTexture(RenderTexture existing, int width, int height, RenderTextureFormat format, bool enableRandomWrite = true, FilterMode filter = FilterMode.Bilinear)
        {
            width = Mathf.Max(8, width);
            height = Mathf.Max(8, height);
            if (existing != null && existing.width == width && existing.height == height &&
                existing.format == format && existing.enableRandomWrite == enableRandomWrite && existing.IsCreated())
                return existing;

            if (existing != null)
            {
                existing.Release();
                UnityEngine.Object.Destroy(existing);
            }
            var rt = new RenderTexture(width, height, 0, format, RenderTextureReadWrite.Linear)
            {
                enableRandomWrite = enableRandomWrite,
                filterMode = filter,
                wrapMode = TextureWrapMode.Clamp
            };
            rt.Create();
            return rt;
        }
    }
}
