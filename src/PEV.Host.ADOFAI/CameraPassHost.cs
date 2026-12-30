using System;
using System.Collections.Generic;
using System.Linq;
using PEV.Contracts.Output;
using PEV.Core;
using UnityEngine;

namespace PEV.Output
{
    /// <summary>
    /// Surface 6 and 7: Single unified camera post-processing arbitrator.
    /// Orders passes by (Stage, Order, Sequence), ping-pongs RenderTextures cleanly,
    /// and isolates any failing pass by passthrough Blit so one faulty .event never black-screens.
    /// </summary>
    internal sealed class CameraPassHost : ICameraPassHost
    {
        internal static readonly CameraPassHost Instance = new CameraPassHost();

        internal sealed class Registration : IDisposable
        {
            internal CameraPassDescriptor Desc;
            internal Action<RenderTexture, RenderTexture, CameraPassContext> Render;
            internal long Seq;
            internal bool Disposed;

            public void Dispose()
            {
                if (Disposed) return;
                Disposed = true;
                if (Passes.Remove(this)) EnsureRunners();
            }
        }

        private static readonly List<Registration> Passes = new List<Registration>();
        private static CameraPassRunner _main, _ui;
        private static long _nextSeq;

        public IDisposable RegisterPass(
            CameraPassDescriptor descriptor,
            Action<RenderTexture, RenderTexture, CameraPassContext> render)
        {
            if (render == null) throw new ArgumentNullException(nameof(render));
            if (descriptor.Target != CameraTargetKind.Main && descriptor.Target != CameraTargetKind.Ui)
                throw new ArgumentOutOfRangeException(nameof(descriptor));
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
            foreach (var pass in Passes) pass.Disposed = true;
            Passes.Clear();
            Detach(ref _main);
            Detach(ref _ui);
        }

        internal static void ClearOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return;
            int removed = Passes.RemoveAll(p =>
            {
                if (!string.Equals(p.Desc.OwnerId, ownerId, StringComparison.Ordinal)) return false;
                p.Disposed = true;
                return true;
            });
            if (removed != 0) EnsureRunners();
        }

        internal static int ActivePassCount => Passes.Count;

        internal static int CountPassesForOwner(string ownerId)
        {
            if (string.IsNullOrEmpty(ownerId)) return 0;
            return Passes.Count(p => string.Equals(p.Desc.OwnerId, ownerId, StringComparison.Ordinal));
        }

        internal static int CountPassesForPackage(string packageId)
        {
            if (string.IsNullOrEmpty(packageId)) return 0;
            string prefix = packageId + "@";
            return Passes.Count(p => string.Equals(p.Desc.OwnerId, packageId, StringComparison.Ordinal) ||
                (p.Desc.OwnerId != null && p.Desc.OwnerId.StartsWith(prefix, StringComparison.Ordinal)));
        }

        internal static void EnsureRunners()
        {
            bool main = false, ui = false;
            foreach (var pass in Passes)
            {
                if (pass.Desc.Target == CameraTargetKind.Main) main = true;
                else ui = true;
            }
            if (!main) Detach(ref _main);
            if (!ui) Detach(ref _ui);
            try
            {
                if (main) AttachTo(ref _main, DecorationVisualHostImpl.Instance.MainCamera, CameraTargetKind.Main);
                if (ui) AttachTo(ref _ui, DecorationVisualHostImpl.Instance.UiCamera, CameraTargetKind.Ui);
            }
            catch { } // No camera during scene transitions; retry next frame.
        }

        private static void Detach(ref CameraPassRunner slot)
        {
            var runner = slot;
            slot = null;
            if (ReferenceEquals(runner, null) || runner == null) return;
            runner.enabled = false;
            UnityEngine.Object.Destroy(runner);
        }

        private static void AttachTo(ref CameraPassRunner slot, Camera camera, CameraTargetKind kind)
        {
            if (slot != null && camera != null && slot.Camera == camera)
            {
                if (!slot.enabled) slot.enabled = true;
                return;
            }
            Detach(ref slot);
            if (camera == null) return;
            // Destroy is deferred. Do not reuse a disabled runner if a pass is
            // re-registered on this camera before the frame ends.
            slot = camera.gameObject.AddComponent<CameraPassRunner>();
            slot.Camera = camera;
            slot.TargetKind = kind;
        }

        // Stages order only our own callbacks inside a single OnRenderImage.
        // Registrations made by a callback wait one frame; removals apply now.
        internal static IEnumerable<(Registration Pass, bool Last)> FramePasses(CameraTargetKind kind)
        {
            var snapshot = Passes.FindAll(p => p.Desc.Target == kind);
            for (int i = 0; i < snapshot.Count; i++)
                if (!snapshot[i].Disposed) yield return (snapshot[i], i == snapshot.Count - 1);
        }

        internal static void Execute(Camera camera, CameraTargetKind kind, RenderTexture source, RenderTexture destination)
        {
            bool isEditorPreview = Editor.EditorHostImpl.IsEditing(ADOBase.editor);
            var ctx = new CameraPassContext(camera, source.width, source.height, isEditorPreview);
            RenderTexture cur = source;
            RenderTexture tempA = null, tempB = null;
            try
            {
                foreach (var item in FramePasses(kind))
                {
                    var dst = destination;
                    if (!item.Last)
                    {
                        var desc = source.descriptor;
                        desc.depthBufferBits = 0;
                        if (tempA == null) tempA = RenderTexture.GetTemporary(desc);
                        else if (tempB == null) tempB = RenderTexture.GetTemporary(desc);
                        dst = ReferenceEquals(cur, tempA) ? tempB : tempA;
                    }
                    RunSingle(item.Pass, cur, dst, ctx);
                    cur = dst;
                }
                // The callback that would have rendered to destination may have
                // been revoked while an earlier pass was drawing to a temporary.
                if (!ReferenceEquals(cur, destination)) Graphics.Blit(cur, destination);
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
                reg.Dispose();
                Graphics.Blit(src, dst);
                Plugin.Log($"[{reg.Desc.OwnerId}] camera pass '{reg.Desc.PassName}' faulted; bypassed: {e.GetType().Name}");
            }
            finally
            {
                RenderTexture.active = prevActive;
            }
        }

        private sealed class CameraPassRunner : MonoBehaviour
        {
            internal CameraTargetKind TargetKind;
            internal Camera Camera;

            private void OnRenderImage(RenderTexture source, RenderTexture destination)
            {
                if (!ReferenceEquals(this, TargetKind == CameraTargetKind.Main ? _main : _ui))
                {
                    Graphics.Blit(source, destination);
                    return;
                }
                Execute(Camera, TargetKind, source, destination);
            }
        }
    }
}
