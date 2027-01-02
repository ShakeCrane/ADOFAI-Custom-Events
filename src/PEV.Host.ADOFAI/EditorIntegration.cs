using System;
using System.Collections.Generic;
using System.Reflection;
using ADOFAI;
using HarmonyLib;
using PEV.Registry;
using PEV.Storage;
using PEV.Core;

namespace PEV.Editor
{
    /// <summary>
    /// Keeps instance data in step with what the editor does to events.
    ///
    /// The editor creates, copies and deletes LevelEvent objects without knowing about
    /// our storage. Each of those actions needs a matching change on the data side:
    ///
    ///   place  -> attach fresh data with a new uid
    ///   copy   -> attach a clone with a *different* uid, or two instances would share one
    ///             comment and overwrite each other on save
    ///   delete -> detach, so the comment is not written back
    ///
    /// Events that already existed at load time are attached by LevelStorage.Restore and
    /// must not be touched here.
    /// </summary>
    internal static class EditorIntegration
    {
        [HarmonyPatch]
        internal static class AddEventPatch
        {
            public static System.Reflection.MethodBase TargetMethod()
            {
                return AccessTools.Method(typeof(scnEditor), "AddEvent",
                    new[] { typeof(int), typeof(LevelEventType) });
            }

            public static void Postfix(int floorID, LevelEventType eventType)
            {
                try
                {
                    var manifest = FindManifest(eventType);
                    if (manifest == null) return;

                    // The editor just appended the new event; it is the last one on this floor.
                    var data = new EventInstanceData
                    {
                        Id = manifest.Id,
                        PackageId = manifest.PackageId,
                        Version = manifest.Version,
                        Uid = StableUid()
                    };
                    data.Materialize(manifest.Params);

                    var ev = FindNewest(floorID, eventType);
                    if (ev == null) return;

                    var level = ADOBase.editor.levelData;
                    if (!ReferenceEquals(level, LevelStorage.Current)) LevelStorage.ReconcileActiveIndex(level);
                    LevelStorage.SeedActionProperties(ev, manifest, data);
                    LevelStorage.Attach(ev, data, level);
                    RedrawIndicators(floorID);
                    EditorPreviewHost.MarkDirty(new PEV.Contracts.Storage.EventUid(data.Uid));

                    Plugin.Log($"placed '{manifest.Id}' uid={data.Uid} at floor {floorID}");
                }
                catch (Exception e)
                {
                    Plugin.Log("AddEvent hook failed: " + e);
                }
            }
        }

        [HarmonyPatch]
        internal static class CopyEventPatch
        {
            public static System.Reflection.MethodBase TargetMethod()
            {
                return AccessTools.Method(typeof(scnEditor), "CopyEvent",
                    new[] { typeof(LevelEvent), typeof(int) });
            }

            /// <summary>
            /// CopyShallow duplicates the LevelEvent but our data map is keyed by object
            /// reference, so the copy starts unattached. Give it its own uid: sharing one
            /// would make both instances write the same comment.
            /// </summary>
            public static void Postfix(LevelEvent eventToCopy, int floor, LevelEvent __result)
            {
                try
                {
                    LevelStorage.FinishEditorCopy(eventToCopy, __result);
                    if (!LevelStorage.TryGetData(__result, out var clone)) return;
                    EditorPreviewHost.MarkDirty(new PEV.Contracts.Storage.EventUid(clone.Uid));
                    Plugin.Log($"copied '{clone.Id}' -> uid={clone.Uid} at floor {__result.floor}");
                }
                catch (Exception e)
                {
                    Plugin.Log("CopyEvent hook failed: " + e);
                }
            }
        }

        private static scnEditor.FloorData StageFloor(LevelStorage.PasteBatch batch, scnEditor.FloorData floor, bool decorations)
        {
            floor.levelEventData = batch.Stage(floor.levelEventData, false);
            if (decorations) floor.attachedDecorations = batch.Stage(floor.attachedDecorations, true);
            return floor;
        }

        [HarmonyPatch(typeof(scnEditor), "PasteEvents")]
        private static class PasteEventsPatch
        {
            private static bool Prefix(scnEditor __instance, scrFloor targetFloor, ref scnEditor.FloorData floorData,
                bool alsoPasteDecorations, out bool __state)
            {
                __state = false;
                try
                {
                    var batch = new LevelStorage.PasteBatch();
                    var staged = StageFloor(batch, floorData, alsoPasteDecorations);
                    if (!batch.HasRows) return true;
                    batch.Prepare(__instance.levelData, targetFloor?.seqID);
                    floorData = staged;
                    __state = true;
                    return true;
                }
                catch (Exception e) { return RejectPaste(e); }
            }

            private static void Postfix(scnEditor __instance, bool __state)
            {
                if (__state) LevelStorage.EnsureUniqueIdentities(__instance.levelData);
            }
        }

        [HarmonyPatch]
        private static class PasteClipboardPatch
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(scnEditor), "PasteFloors", new[] { typeof(bool) });
                yield return AccessTools.Method(typeof(scnEditor), "PasteDecorations", new[] { typeof(bool) });
            }

            private static bool Prefix(scnEditor __instance, MethodBase __originalMethod, bool __0, out List<object> __state)
            {
                __state = null;
                var source = __instance.clipboard;
                if (source == null || source.Count == 0) return true;
                try
                {
                    var batch = new LevelStorage.PasteBatch();
                    List<object> staged;
                    if (__originalMethod.Name == "PasteFloors")
                    {
                        staged = new List<object>(source);
                        for (int i = 0; i < source.Count; ++i)
                            if (source[i] is scnEditor.FloorData floor) staged[i] = StageFloor(batch, floor, __0);
                    }
                    else staged = batch.Stage(source, true);
                    if (!batch.HasRows) return true;
                    batch.Prepare(__instance.levelData);
                    __state = source;
                    __instance.clipboard = staged;
                    return true;
                }
                catch (Exception e) { return RejectPaste(e); }
            }

            private static void Finalizer(scnEditor __instance, List<object> __state)
            {
                if (__state == null) return;
                __instance.clipboard = __state;
                LevelStorage.EnsureUniqueIdentities(__instance.levelData);
            }
        }

        private static bool RejectPaste(Exception e)
        {
            Plugin.Log("Paste cancelled: " + e.Message);
            PEV.Core.HostRuntimeGateway.Runtime.ReportAdd("Event", "未粘贴事件：" + e.Message);
            PEV.Core.HostRuntimeGateway.Runtime.ReportSchedule();
            return false;
        }

        [HarmonyPatch]
        internal static class RemoveEventPatch
        {
            public static System.Reflection.MethodBase TargetMethod()
            {
                return AccessTools.Method(typeof(scnEditor), "RemoveEvent",
                    new[] { typeof(LevelEvent), typeof(bool) });
            }

            /// <summary>
            /// Detaches in Postfix (AFTER scnEditor.RemoveEvent's internal SaveStateScope clones LevelData
            /// for Undo history) so Undo snapshots always retain EventInstanceData.
            /// </summary>
            public static void Postfix(LevelEvent evnt)
            {
                try
                {
                    if (LevelStorage.TryGetData(evnt, out var data))
                    {
                        LevelStorage.Detach(evnt);
                        EditorPreviewHost.MarkDirty(new PEV.Contracts.Storage.EventUid(data.Uid));
                        Plugin.Log($"removed '{data.Id}' uid={data.Uid}");
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log("RemoveEvent hook failed: " + e);
                }
            }
        }

        // The native undo path swaps levelData before DeselectFloors, then rebuilds the
        // path, selection and panels. Rebind before those consumers run, not only at exit.
        [ThreadStatic] private static int _undoDepth;

        [HarmonyPatch(typeof(scnEditor), "UndoOrRedo", typeof(bool))]
        private static class HistoryScope
        {
            private static void Prefix() => ++_undoDepth;
            private static void Finalizer() => --_undoDepth;
        }

        [HarmonyPatch(typeof(scnEditor), "DeselectFloors", typeof(bool))]
        private static class HistoryRebind
        {
            private static void Prefix(scnEditor __instance)
            {
                if (_undoDepth > 0 && !ReferenceEquals(__instance.levelData, LevelStorage.Current))
                    LevelStorage.ReconcileActiveIndex(__instance.levelData);
            }
        }

        private static Model.EventManifest FindManifest(LevelEventType type)
        {
            return EventRegistry.TryGetByType(type, out var m) ? m : null;
        }

        private static LevelEvent FindNewest(int floor, LevelEventType type)
        {
            var list = ADOBase.editor != null ? ADOBase.editor.events : null;
            if (list == null) return null;
            LevelEvent found = null;
            foreach (var ev in list)
                if (ev.floor == floor && ev.eventType == type) found = ev;
            return found;
        }

        private static string StableUid() => PEV.Util.StableId.NewUid();

        /// <summary>
        /// The editor's tile badge (EventIndicator) is only created for events whose data
        /// contains angleOffset; every native event carries one. Custom events do not, so
        /// without this they place and edit fine but show nothing on the tile.
        ///
        /// The key is not declared as a PEV param, so it never surfaces in the properties
        /// panel, but it still encodes into the file — where vanilla simply ignores it.
        /// </summary>
        /// <summary>
        /// Redraws one tile's event badges. The editor only keeps indicators alive for the
        /// selected floor, so any code that mutates an event must refresh it explicitly.
        /// </summary>
        internal static void RedrawIndicators(int floor)
        {
            try
            {
                var editor = ADOBase.editor;
                if (editor == null) return;
                if (editor.floors == null || floor < 0 || floor >= editor.floors.Count) return;
                editor.ShowEventIndicators(editor.floors[floor]);
            }
            catch (Exception e)
            {
                Plugin.Log("indicator refresh failed: " + e.Message);
            }
        }

        internal static void EnsureAngleOffset(LevelEvent ev)
        {
            if (ev == null) return;
            try
            {
                object existing = ev.Get<object>("angleOffset");
                if (existing == null) ev["angleOffset"] = 0f;
            }
            catch { }
        }
    }
}
