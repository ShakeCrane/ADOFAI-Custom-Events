using System;
using System.Collections.Generic;
using System.Linq;
using PEV.Contracts.Output;
using PEV.Core;
using UnityEngine;

namespace PEV.Output
{
    /// <summary>
    /// Surface 6 & 7: Single unified camera post-processing arbitrator.
    /// Orders passes by (Stage, Order, Sequence), ping-pongs RenderTextures cleanly,
    /// and isolates any failing pass by passthrough Blit so one faulty .event never black-screens.
    /// </summary>
    internal sealed class CameraPassHost : ICameraPassHost
    {
        internal static readonly CameraPassHost Instance = new CameraPassHost();

        private sealed class Registration : IDisposable
        {
            internal CameraPassDescriptor Desc;
            internal Action<RenderTexture, RenderTexture, CameraPassContext> Render;
            internal long Seq;
            internal bool Disposed;
            internal bool Faulted;

            public void Dispose()
            {
                if (Disposed) return;
                Disposed = true;
                Remove(this);
            }
        }

        private static readonly List<Registration> Passes = new List<Registration>();
        private static readonly Dictionary<Camera, CameraPassRunner> Runners = new Dictionary<Camera, CameraPassRunner>();
        private static long _nextSeq;

        public IDisposable RegisterPass(
            CameraPassDescriptor descriptor,
            Action<RenderTexture, RenderTexture, CameraPassContext> render)
        {
            if (render == null) throw new ArgumentNullException(nameof(render));
            var reg = new Registration
            {
                Desc = descriptor,
                Render = render,
                Seq = ++_nextSeq
            };
            Passes.Add(reg);
            Passes.Sort((a, b) =>
            {
                int c = a.Desc.Stage.CompareTo(b.Desc.Stage);
                if (c != 0) return c;
                c = a.Desc.Order.CompareTo(b.Desc.Order);
                return c != 0 ? c : a.Seq.CompareTo(b.Seq);
            });
            EnsureRunners();
            return reg;
        }

        internal static void ClearAll()
        {
            Passes.Clear();
            foreach (var r in Runners.Values)
                if (r != null) UnityEngine.Object.Destroy(r);
            Runners.Clear();
        }

        internal static void ClearOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            Passes.RemoveAll(p => string.Equals(p.Desc.OwnerId, ownerId, StringComparison.Ordinal));
        }

        internal static int ActivePassCount => Passes.Count(p => !p.Disposed && !p.Faulted);

        internal static int CountPassesForOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return 0;
            return Passes.Count(p => !p.Disposed && !p.Faulted &&
                string.Equals(p.Desc.OwnerId, ownerId, StringComparison.Ordinal));
        }

        internal static int CountPassesForPackage(string packageId)
        {
            if (string.IsNullOrEmpty(packageId)) return 0;
            string prefix = packageId + "@";
            return Passes.Count(p => !p.Disposed && !p.Faulted &&
                (string.Equals(p.Desc.OwnerId, packageId, StringComparison.Ordinal) ||
                 (p.Desc.OwnerId != null && p.Desc.OwnerId.StartsWith(prefix, StringComparison.Ordinal))));
        }

        private static void Remove(Registration reg)
        {
            Passes.Remove(reg);
        }

        internal static void EnsureRunners()
        {
            try
            {
                var dead = Runners.Where(kv => kv.Key == null || kv.Value == null).Select(kv => kv.Key).ToList();
                foreach (var k in dead) Runners.Remove(k);

                if (Passes.Count == 0) return;
                AttachTo(DecorationVisualHostImpl.Instance.MainCamera, CameraTargetKind.Main);
                AttachTo(DecorationVisualHostImpl.Instance.UiCamera, CameraTargetKind.Ui);
            }
            catch { }
        }

        private static void AttachTo(Camera cam, CameraTargetKind kind)
        {
            if (cam == null) return;
            if (Runners.TryGetValue(cam, out var existing) && existing != null) return;
            var runner = cam.gameObject.GetComponent<CameraPassRunner>();
            if (runner == null) runner = cam.gameObject.AddComponent<CameraPassRunner>();
            runner.TargetKind = kind;
            Runners[cam] = runner;
        }

        internal static void Execute(Camera camera, CameraTargetKind kind, RenderTexture source, RenderTexture destination)
        {
            var matching = new List<Registration>();
            for (int i = 0; i < Passes.Count; i++)
            {
                var p = Passes[i];
                if (!p.Disposed && !p.Faulted && p.Desc.Target == kind)
                    matching.Add(p);
            }

            if (matching.Count == 0)
            {
                Graphics.Blit(source, destination);
                return;
            }

            bool isEditorPreview = Editor.EditorHostImpl.IsEditing(ADOBase.editor);
            var ctx = new CameraPassContext(camera, source.width, source.height, isEditorPreview);

            if (matching.Count == 1)
            {
                RunSingle(matching[0], source, destination, ctx);
                return;
            }

            var desc = source.descriptor;
            desc.depthBufferBits = 0;
            RenderTexture cur = source;
            RenderTexture tempA = null, tempB = null;
            try
            {
                for (int i = 0; i < matching.Count; i++)
                {
                    bool last = i == matching.Count - 1;
                    RenderTexture dst;
                    if (last)
                    {
                        dst = destination;
                    }
                    else
                    {
                        if (tempA == null) tempA = RenderTexture.GetTemporary(desc);
                        else if (tempB == null) tempB = RenderTexture.GetTemporary(desc);
                        dst = ReferenceEquals(cur, tempA) ? tempB : tempA;
                    }
                    RunSingle(matching[i], cur, dst, ctx);
                    cur = dst;
                }
            }
            finally
            {
                if (tempA != null) RenderTexture.ReleaseTemporary(tempA);
                if (tempB != null) RenderTexture.ReleaseTemporary(tempB);
            }
        }

        private static void RunSingle(Registration reg, RenderTexture src, RenderTexture dst, CameraPassContext ctx)
        {
            var prevActive = RenderTexture.active;
            try
            {
                reg.Render(src, dst, ctx);
            }
            catch (Exception e)
            {
                reg.Faulted = true;
                Plugin.Log($"[{reg.Desc.OwnerId}] camera pass '{reg.Desc.PassName}' faulted; bypassed: {e.Message}");
                Graphics.Blit(src, dst);
            }
            finally
            {
                RenderTexture.active = prevActive;
            }
        }

        private sealed class CameraPassRunner : MonoBehaviour
        {
            internal CameraTargetKind TargetKind;
            private Camera _cam;

            private void Awake() { _cam = GetComponent<Camera>(); }

            private void OnRenderImage(RenderTexture source, RenderTexture destination)
            {
                Execute(_cam, TargetKind, source, destination);
            }
        }
    }
}
