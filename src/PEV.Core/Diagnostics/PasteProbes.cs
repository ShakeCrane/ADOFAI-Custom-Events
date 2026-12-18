#if PEV_DIAGNOSTICS
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ADOFAI;
using PEV.Loading;
using PEV.Registry;
using PEV.Storage;
using UnityEngine;

namespace PEV.Diagnostics
{
    internal static class PasteProbes
    {
        private sealed class Expected
        {
            internal string Id, Key, Version, Hash, SourceUid, ClipboardUid, PastedUid;
            internal float Value;

            internal void Check(EventInstanceData data, ChartDependencies.Entry pin)
            {
                Require(data.PackageId == Id && data.Version == Version && !string.IsNullOrEmpty(data.Uid), Id + ": identity");
                Require(data.Raw.TryGetValue(Key, out var value) && (float)value == Value, $"{Id}: {Key}={value}, expected {Value}");
                Require(pin?.PackageId == Id && pin.Version == Version && pin.ContentHash == Hash, Id + ": source lock");
            }
        }

        internal static IEnumerator Run(scnEditor editor, string blankPath, Action<string, bool, string> record)
        {
            var previous = editor.clipboard.ToArray();
            var content = editor.clipboardContent;
            string folder = "paste-" + Guid.NewGuid().ToString("N");
            string stage = "SETUP";
            try
            {
                // Drive both iterators here so a failed load/assertion still runs the return trip.
                foreach (var routine in new[] { Probe(), Open(editor, blankPath) })
                {
                    var steps = routine.GetEnumerator();
                    while (true)
                    {
                        try { if (!steps.MoveNext()) break; }
                        catch (Exception e)
                        {
                            record("V2-PASTE-" + stage, false, $"{folder}: {e.GetType().Name}: {e.Message}");
                            break;
                        }
                        yield return steps.Current;
                    }
                    stage = "RETURN";
                }
            }
            finally
            {
                editor.clipboard.Clear();
                editor.clipboard.AddRange(previous);
                editor.clipboardContent = content;
            }

            IEnumerable Probe()
            {
                var rows = new[]
                {
                    new Expected { Id = "pev.pulse", Key = "cycles", Value = 6.5f },
                    new Expected { Id = "pev.screen-shake", Key = "strength", Value = 7.25f }
                };
                string root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(blankPath)), folder);
                string sourceDir = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
                string targetDir = Directory.CreateDirectory(Path.Combine(root, "missing")).FullName;
                string source = Path.Combine(sourceDir, "level.adofai");
                string target = Path.Combine(targetDir, "level.adofai");
                File.Copy(blankPath, source);
                File.Copy(blankPath, target);
                foreach (var row in rows)
                {
                    Require(EventRegistry.TryGetById(row.Id, out var manifest), "missing fixture: " + row.Id);
                    File.Copy(manifest.SourcePath, Path.Combine(sourceDir, Path.GetFileName(manifest.SourcePath)));
                }

                stage = "COPY";
                foreach (var wait in Open(editor, source)) yield return wait;
                editor.SelectFloor(editor.floors[1], false);
                foreach (var row in rows) editor.AddEventAtSelected(EventRegistry.GetVirtualType(row.Id));
                yield return null;
                // Last panel edit and CopyFloor share a frame. No snapshot or encode to flush the edit.
                foreach (var row in rows)
                {
                    var type = EventRegistry.GetVirtualType(row.Id);
                    var ev = editor.levelData.levelEvents.SingleOrDefault(e => e.floor == 1 && e.eventType == type);
                    Require(LevelStorage.TryGetData(ev, out var data) && LevelStorage.IsEventActive(ev, data) &&
                        data.Id == row.Id && data.Source?.ContentHash?.Length == 64, "unbound source: " + row.Id);
                    row.Hash = data.Source.ContentHash;
                    row.Version = data.Version;
                    row.SourceUid = data.Uid;
                    ev[row.Key] = row.Value;
                }
                editor.CopyFloor(editor.floors[1]);
                CheckClipboard(editor, rows);
                foreach (var wait in Open(editor, target)) yield return wait;
                CheckClipboard(editor, rows);
                record("V2-PASTE-COPY", true, folder + ": two edits survived the chart switch");

                stage = "MISSING";
                int floors = editor.floors.Count, actions = editor.levelData.levelEvents.Count;
                Require(LevelStorage.AttachedCount == 0 && rows.All(r => !EventRegistry.TryGetById(r.Id, out _)), "target not empty");
                editor.SelectFloor(editor.floors[1], false);
                editor.PasteFloors();
                yield return null;
                CheckTarget(editor, rows, floors + 1);
                CheckClipboard(editor, rows);
                record("V2-PASTE-MISSING", true, "one floor, two read-only rows with new UIDs");

                stage = "SAVE";
                Save(editor, target, rows);
                stage = "UNDO";
                editor.Undo();
                yield return null;
                Require(Current(editor) && editor.floors.Count == floors && editor.levelData.levelEvents.Count == actions &&
                    LevelStorage.AttachedCount == 0, "one undo did not restore the empty target");
                stage = "REDO";
                editor.Redo();
                yield return null;
                CheckTarget(editor, rows, floors + 1);
                record("V2-PASTE-REDO", true, "save, undo, redo retained both identities");

                stage = "RESAVE";
                Save(editor, target, rows);
                stage = "REOPEN";
                foreach (var wait in Open(editor, target)) yield return wait;
                CheckTarget(editor, rows, floors + 1, reopened: true);
                record("V2-PASTE-REOPEN", true, target);
            }
        }

        private static void CheckClipboard(scnEditor editor, Expected[] rows)
        {
            Require(editor.clipboard.Count == 1 && editor.clipboard[0] is scnEditor.FloorData, "expected one clipboard floor");
            var floor = (scnEditor.FloorData)editor.clipboard[0];
            foreach (var row in rows)
            {
                var ev = floor.levelEventData.SingleOrDefault(e => LevelStorage.TryGetClipboardData(e, out var d) && d.Id == row.Id);
                Require(LevelStorage.TryGetClipboardData(ev, out var data), row.Id + ": missing from clipboard");
                row.Check(data, data.Source);
                row.ClipboardUid ??= data.Uid;
                Require(!data.IsPlaceholder && data.Uid == row.ClipboardUid && !rows.Any(r => r.SourceUid == data.Uid),
                    row.Id + ": clipboard mutated or source UID reused");
            }
        }

        private static void CheckTarget(scnEditor editor, Expected[] rows, int floors, bool reopened = false)
        {
            Require(Current(editor) && editor.floors.Count == floors && LevelStorage.AttachedCount == rows.Length,
                $"floors={editor.floors.Count}/{floors}, attached={LevelStorage.AttachedCount}/{rows.Length}");
            foreach (var row in rows)
            {
                var ev = editor.levelData.levelEvents.SingleOrDefault(e => LevelStorage.TryGetData(e, out var d) && d.Id == row.Id);
                Require(LevelStorage.TryGetData(ev, out var data), row.Id + ": missing target binding");
                row.Check(data, data.Source);
                row.PastedUid ??= data.Uid;
                Require(ev.floor == 2 && data.Uid == row.PastedUid && !data.IsCopyPendingReUid, row.Id + ": floor or pasted UID");
                bool missing = EventRegistry.TryGetByType(ev.eventType, out var m) && m.IsPlaceholder;
                Require(!EventRegistry.TryGetById(row.Id, out _) && data.IsPlaceholder &&
                    (missing || !reopened && ev.eventType == LevelEventType.EditorComment) &&
                    !LevelStorage.TryCreateMutation(ev, out _, out _) && !LevelStorage.TryCreateSnapshot(ev, out _, out _),
                    row.Id + ": expected read-only placeholder, got " + (int)ev.eventType);
            }
            Require(rows.SelectMany(r => new[] { r.SourceUid, r.ClipboardUid, r.PastedUid }).Distinct().Count() == rows.Length * 3,
                "UID reuse between originals, clipboard or pasted rows");
        }

        private static void Save(scnEditor editor, string target, Expected[] rows)
        {
            Require(Current(editor) && ChartPackages.SamePath(ADOBase.levelPath, target), "wrong save target");
            long before = ChartPackages.SaveRevision;
            editor.SaveLevel();
            Require(ChartPackages.SaveRevision > before, "no confirmed SaveLevel write");
            var root = GDMiniJSON.Json.Deserialize(File.ReadAllText(target)) as Dictionary<string, object>;
            var saved = ChartDependencies.UsedEvents(root).ToList();
            var locks = ChartDependencies.Read(root);
            Require(saved.Count == rows.Length && locks.Error == null && locks.Entries.Count == rows.Length, "saved rows/locks");
            foreach (var row in rows)
            {
                var data = saved.SingleOrDefault(d => d.Id == row.Id);
                Require(data != null, row.Id + ": missing saved carrier");
                row.Check(data, locks.Find(row.Id));
                Require(data.Uid == row.PastedUid, row.Id + ": saved UID");
            }
        }

        private static bool Current(scnEditor editor) => ReferenceEquals(LevelStorage.Current, editor.levelData) &&
            ChartPackages.IsCurrent(editor.levelData);

        private static IEnumerable Open(scnEditor editor, string path)
        {
            var session = LevelStorage.Session;
            editor.OpenLevel(path);
            float start = Time.realtimeSinceStartup;
            do
            {
                yield return null;
                Require(Time.realtimeSinceStartup - start < 20f, "open timeout: " + path);
            } while (editor.isLoading || ReferenceEquals(session, LevelStorage.Session));
            yield return new WaitForSecondsRealtime(0.4f);
            Require(!editor.isLoading && Current(editor) && ChartPackages.SamePath(ADOBase.levelPath, path), "failed to open " + path);
        }

        private static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
    }
}
#endif
