using System;
using PEV.Model;
using ADOFAI;
using HarmonyLib;
using PEV.Core;
using PEV.Registry;
using PEV.Storage;
using UnityEngine;

namespace PEV.Editor
{
    /// <summary>
    /// Places a decoration-backed event the way the editor places a decoration.
    ///
    /// The palette button for a decoration-backed manifest must not create a custom event
    /// type: it has to produce a real AddDecoration row, because that row is what the engine
    /// indexes, draws a gizmo for, and finds by tag in MoveDecorations.
    ///
    /// So the click is intercepted and handed to scnEditor.AddDecoration, the game's own
    /// placement entry. That call already knows where a new decoration belongs — on the
    /// selected tile with zero offset, or at the camera centre when nothing is selected —
    /// and it already registers the object. Reimplementing that would be both longer and
    /// subtly wrong.
    /// </summary>
    internal static class DecorationPlacement
    {
        [HarmonyPatch]
        internal static class AddEventAtSelectedPatch
        {
            public static System.Reflection.MethodBase TargetMethod()
            {
                return AccessTools.Method(typeof(scnEditor), "AddEventAtSelected",
                    new[] { typeof(LevelEventType) });
            }

            public static bool Prefix(LevelEventType eventType)
            {
                if (!EventRegistry.TryGetByType(eventType, out var manifest)) return true;
                var editor = ADOBase.editor;
                if (manifest.IsPlaceholder || !HostRuntimeGateway.Runtime.EditorIsEditing(editor)) return false;
                int? floor = null;
                if (editor.selectedFloors?.Count == 1)
                {
                    var selected = editor.selectedFloors[0];
                    if (selected == null || !HostRuntimeGateway.Runtime.EditorCanPlace(editor, manifest, selected.seqID)) return false;
                    floor = selected.seqID;
                }
                if (!manifest.DecorationBacked) return floor.HasValue;
                // A decoration without a selected tile uses the editor's camera-centred placement.
                HostRuntimeGateway.Runtime.EditorPlace(editor, manifest, floor, null);
                return false;
            }
        }

        /// <summary>
        /// Duplicating or pasting a decoration must give the copy its own identity. Every native
        /// path that inserts a decoration row (PasteDecorations, DuplicateDecorations, PasteFloors,
        /// PasteEvents) funnels through AddDecoration(LevelEvent, int).
        /// </summary>
        [HarmonyPatch]
        internal static class AddDecorationRowPatch
        {
            public static System.Reflection.MethodBase TargetMethod()
            {
                return AccessTools.Method(typeof(scnEditor), "AddDecoration",
                    new[] { typeof(LevelEvent), typeof(int) });
            }

            public static void Postfix()
            {
                try
                {
                    EnsureUniqueUids();
                    EditorPreviewHost.MarkDirty(null);
                }
                catch (Exception e) { Plugin.Log("decoration add fixup failed: " + e.Message); }
            }
        }

        [HarmonyPatch]
        internal static class PasteDecorationsPatch
        {
            public static System.Reflection.MethodBase TargetMethod()
            {
                return AccessTools.Method(typeof(scnEditor), "PasteDecorations",
                    new[] { typeof(bool) });
            }

            public static void Postfix()
            {
                try
                {
                    EnsureUniqueUids();
                    EditorPreviewHost.MarkDirty(null);
                }
                catch (Exception e) { Plugin.Log("decoration paste fixup failed: " + e.Message); }
            }
        }

        [HarmonyPatch]
        internal static class UndoOrRedoPatch
        {
            public static System.Reflection.MethodBase TargetMethod()
            {
                return AccessTools.Method(typeof(scnEditor), "UndoOrRedo",
                    new[] { typeof(bool) });
            }

            public static void Postfix()
            {
                try
                {
                    EnsureUniqueUids();
                    EditorPreviewHost.MarkDirty(null);
                }
                catch (Exception e) { Plugin.Log("undo/redo identity fixup failed: " + e.Message); }
            }
        }

        /// <summary>
        /// Keeps the payload in step with what the panel shows.
        ///
        /// Property edits land in the row's data dictionary, but the payload — the only
        /// place our parameters survive a save — is written by LevelStorage.SyncDecorations.
        /// Running it as the row updates means a save immediately after an edit already
        /// carries the new values, with no "did you touch anything else" dependency.
        /// </summary>
        [HarmonyPatch]
        internal static class DecorationChangedPatch
        {
            public static System.Reflection.MethodBase TargetMethod()
            {
                // UpdateDecorationObject(LevelEvent) — one argument. Finding it by signature
                // matters: a miss here makes PatchAll throw and the whole mod fails to load.
                return AccessTools.Method(typeof(scnEditor), "UpdateDecorationObject",
                    new[] { typeof(LevelEvent) });
            }

            public static void Postfix(LevelEvent e)
            {
                try
                {
                    if (e == null) return;
                    if (!LevelStorage.TryGetData(e, out _)) return;

                    var level = ADOBase.editor != null ? ADOBase.editor.levelData : null;
                    if (level != null) LevelStorage.SyncDecorations(level);
                    EditorPreviewHost.MarkDirty(null);
                }
                catch (Exception ex)
                {
                    Plugin.Log("decoration sync after edit failed: " + ex.Message);
                }
            }
        }

        private static readonly System.Reflection.MethodInfo CreateDecoration = AccessTools.Method(
            typeof(scnEditor), "CreateDecoration", new[] { typeof(LevelEventType) });

        // Build the real native row before insertion. AddDecoration(LevelEvent, int) creates
        // the object from its initial values and records the correct native undo snapshot.
        internal static LevelEvent Draft(scnEditor editor, EventManifest manifest, int? floor)
        {
            DecorationParams.Publish();
            var family = manifest != null ? manifest.NativeDecorationType : LevelEventType.AddDecoration;
            var row = floor.HasValue
                ? new LevelEvent(floor.Value, family)
                : (LevelEvent)CreateDecoration.Invoke(editor, new object[] { family });
            if (floor.HasValue)
            {
                row["relativeTo"] = DecPlacementType.Tile;
                row["position"] = Vector2.zero;
            }
            row["tag"] = DecorationCarrier.DefaultTag;
            ApplyDecorationDefaults(row, manifest);
            return row;
        }

        // Defaults apply only when placing a new row; existing native values remain intact.
        internal static void ApplyDecorationDefaults(LevelEvent row, PEV.Model.EventManifest manifest)
        {
            // AddParticle.color is a MinMaxGradient in ADOFAI (not a Color/hex string);
            // writing a string there makes LevelEvent.Decode fail on the next chart load.
            if (row != null && !string.IsNullOrEmpty(manifest?.DecorationDefaultColor) &&
                (row.eventType == LevelEventType.AddDecoration || row.eventType == LevelEventType.AddText))
                row["color"] = manifest.DecorationDefaultColor;
        }

        /// <summary>
        /// Gives every decoration-backed row a uid no other row claims.
        ///
        /// LevelData.Copy() — which undo uses — duplicates rows by value, and our uid lives
        /// inside the row's payload, so a copy carries the original's identity. Two rows with
        /// one uid would resolve to one data object after the next decode, and editing one
        /// would silently rewrite the other.
        /// </summary>
        private static void EnsureUniqueUids()
        {
            var level = ADOBase.editor != null ? ADOBase.editor.levelData : null;
            if (level == null) return;

            LevelStorage.SyncDecorations(level);
        }
    }
}
