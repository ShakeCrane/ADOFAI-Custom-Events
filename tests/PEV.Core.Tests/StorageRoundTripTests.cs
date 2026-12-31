using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ADOFAI;
using Newtonsoft.Json.Linq;
using PEV.Model;
using PEV.Registry;
using PEV.Storage;

namespace PEV.Core.Tests
{
    internal static partial class Program
    {
        private const string StorageDateText = "2026-12-17T16:03:00.000+05:30";

        private static void RunStorageRoundTripTests()
        {
            Test("Storage_OpaqueObjectPartition", StorageObjectPartition);
            Test("Storage_PanelProjectionIsNotAnEdit", StoragePanelProjection);
            Test("Storage_UndoCopyKeepsIdentityButRevokesMutation", StorageHistory);
            Test("Storage_PasteMissingPackageKeepsEditsAndIdentity", StoragePortablePaste);
            Test("Storage_PasteRejectsConflictingLockBeforeOverwrite", StoragePasteConflict);
            Test("Storage_DecorationOutputMatchesCarrier", StorageDecorationOutput);
            Test("Storage_EditorCopyCannotStealAnOriginalUid", StorageUidConflict);
        }

        private static void StorageObjectPartition()
        {
            foreach (var value in new object[] { null, "legacy", new object[] { StorageDateText, null },
                new Dictionary<string, object> { ["schema"] = 99, ["payload"] = new[] { StorageDateText } } })
            {
                var level = CreateMinimalLevelData();
                var output = new Dictionary<string, object>();
                var root = new Dictionary<string, object> { ["pev"] = new Dictionary<string, object>
                    { ["schema"] = 2, ["objects"] = value } };
                var state = ChartDependencies.Read(root);
                ChartDependencies.Set(level, state);
                var copy = CreateMinimalLevelData();
                ChartDependencies.Copy(level, copy);
                state.ExtraRootFields["objects"] = "replaced";
                ChartDependencies.Write(copy, output);
                var written = JObject.FromObject(output)["pev"]["objects"];
                Assert(JToken.DeepEquals(written, JObject.FromObject(root)["pev"]["objects"]), "changed objects partition");
            }
        }

        private static void StoragePanelProjection()
        {
            var m = RegisterAuditManifest();
            m.Params.Add(new ParamSpec { Name = "rate", Type = "Float", Default = 0f });
            var info = GCS.levelEventsInfo[((int)EventRegistry.GetVirtualType(m.Id)).ToString()];
            info.propertiesInfo["rate"] = MakeProp("rate", PropertyType.Float, 0f);
            var level = CreateMinimalLevelData();
            string text = "@PEV2 {\"id\":\"" + m.Id + "\",\"pkg\":\"" + m.PackageId + "\",\"uid\":\"a\",\"p\":{" +
                "\"rate\":1.23456789123,\"extra\":{\"when\":\"" + StorageDateText + "\"}}}";
            level.levelEvents.Add(CreateCommentEvent(1, text));
            Assert(LevelStorage.Restore(level).Restored == 1, "failed to restore");
            Assert(LevelStorage.CollectSnapshots(level).Single().GetInt("velocity", -1) == 5, "missing default");
            string Bake()
            {
                var rows = new List<Dictionary<string, object>> { EncodeStubRow(level) };
                LevelStorage.Bake(level, rows);
                return (string)rows[0]["comment"];
            }
            Assert(Bake() == text, "default or panel rounding written on read");
            level.levelEvents[0]["velocity"] = 42;
            var data = EventInstanceData.ParseComment(Bake(), out _);
            Assert((int)data.Raw["velocity"] == 42 && (double)data.Raw["rate"] == 1.23456789123 &&
                data.Raw["extra"]["when"].Type == JTokenType.String && (string)data.Raw["extra"]["when"] == StorageDateText,
                "editing a different field changed original values");
        }

        private static void StoragePortablePaste()
        {
            var m = RegisterAuditManifest();
            var level = Row(m, "{velocity:11}");
            Assert(LevelStorage.Restore(level).Restored == 1, "source restore");
            level.levelEvents[0]["velocity"] = 77;
            var clip = CopyLikeEditor(level.levelEvents[0], out _);
            LevelStorage.Clear();
            EventRegistry.ClearChart();
            var dest = CreateMinimalLevelData();
            var batch = new LevelStorage.PasteBatch();
            var source = new List<LevelEvent> { clip };
            var staged = batch.Stage(source, false);
            batch.Prepare(dest, 1);
            Assert(ReferenceEquals(source[0], clip) && staged[0].eventType == LevelEventType.EditorComment,
                "clipboard changed or missing provider still virtual");
            var paste = CopyLikeEditor(staged[0], out _);
            Assert(LevelStorage.TryGetData(paste, out var copy), "unbound copy");
            string uid = copy.Uid;
            dest.levelEvents.Add(paste);
            LevelStorage.EnsureUniqueIdentities(dest);
            var saved = EventInstanceData.ParseComment(dest.levelEvents[0].GetString("comment"), out _);
            Assert(saved.Uid == uid && uid != "u" && (int)saved.Raw["velocity"] == 77 &&
                !LevelStorage.TryCreateMutation(dest.levelEvents[0], out _, out _), "bad portable copy");
            var root = new Dictionary<string, object>();
            ChartDependencies.Write(dest, root);
            Assert(ChartDependencies.Read(root).Entries.Single().PackageId == m.PackageId, "lost source lock");
        }

        private static void StorageUidConflict()
        {
            var m = RegisterAuditManifest();
            var level = Row(m, "{velocity:11}");
            Assert(LevelStorage.Restore(level).Restored == 1, "source restore");
            var paste = CopyLikeEditor(level.levelEvents[0], out _);
            Assert(LevelStorage.TryGetData(paste, out var data), "missing pasted data");
            string uid = data.Uid;
            var target = Row(m, "{velocity:22}", uid);
            Assert(LevelStorage.Restore(target).Restored == 1, "destination restore");
            target.levelEvents.Insert(0, paste);
            LevelStorage.EnsureUniqueIdentities(target);
            var snapshots = LevelStorage.CollectSnapshots(target);
            Assert(snapshots.Count == 2 && snapshots[0].Uid.Value != uid && snapshots[1].Uid.Value == uid,
                "copy took the destination row's identity");
        }

        private static void StoragePasteConflict()
        {
            var m = RegisterAuditManifest();
            var source = Row(m, "{velocity:11}");
            var old = ChartDependencies.Entry.For(m);
            old.ExtraFields[ChartDependencies.Entry.ContentKey] = new string('A', 64);
            ChartDependencies.Get(source).Entries.Add(old);
            Assert(LevelStorage.Restore(source).Placeholders == 1, "accepted unresolved content lock");
            var dest = Row(m, "{velocity:22}");
            var current = old.Clone();
            current.ExtraFields[ChartDependencies.Entry.ContentKey] = new string('B', 64);
            ChartDependencies.Get(dest).Entries.Add(current);
            var original = dest.levelEvents[0];
            var batch = new LevelStorage.PasteBatch();
            batch.Stage(source.levelEvents, false);
            try { batch.Prepare(dest, 1); }
            catch (InvalidOperationException)
            {
                Assert(ReferenceEquals(original, dest.levelEvents.Single()) && current.ContentHash == new string('B', 64)
                    && old.ContentHash == new string('A', 64), "preflight changed destination or source");
                return;
            }
            throw new Exception("accepted contradictory locks");
        }

        private static void StorageDecorationOutput()
        {
            var level = Deco();
            LevelStorage.SyncDecorations(level);
            var ev = level.decorations[0];
            Assert(LevelStorage.TryGetData(ev, out var bound), "missing bound decoration");
            string encodedTag = DecorationCarrier.SerializedTag(ev, bound);
            var row = new Dictionary<string, object> { ["eventType"] = "AddDecoration", ["floor"] = ev.floor,
                ["tag"] = encodedTag,
                ["decorationImage"] = ev.GetString("decorationImage"), ["maskingTarget"] = ev.GetString("maskingTarget"),
                ["active"] = ev.active, ["locked"] = ev.locked, ["visible"] = ev.visible };
            var root = new Dictionary<string, object> { ["decorations"] = new List<Dictionary<string, object>> { row } };
            LevelStorage.ValidateDecorations(level, root);
            foreach (string key in new[] { "tag", "decorationImage", "maskingTarget", "active", "locked", "visible" })
            {
                var value = row[key];
                row[key] = value is bool flag ? (object)!flag : "changed";
                try { LevelStorage.ValidateDecorations(level, root); }
                catch (InvalidOperationException) { row[key] = value; continue; }
                throw new Exception("accepted changed " + key);
            }
            LevelStorage.Clear();
            try { LevelStorage.ValidateDecorations(level, root); }
            catch (InvalidOperationException) { return; }
            throw new Exception("accepted stale decoration after teardown");
        }

        private static void StorageHistory()
        {
            var m = RegisterAuditManifest();
            var level = Row(m, "{velocity:10}", "same");
            Assert(LevelStorage.Restore(level).Restored == 1, "failed to restore");
            var source = level.levelEvents[0];
            Assert(LevelStorage.TryCreateMutation(source, out var old, out _), "missing handle");
            source["velocity"] = 15;
            var history = CreateMinimalLevelData();
            var copy = source.Copy();
            LevelStorage.PropagateCopy(source, copy);
            history.levelEvents.Add(copy);
            var patch = typeof(LevelStorage).GetNestedType("HistoryCopyPatch", BindingFlags.NonPublic);
            patch.GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { history });
            source["velocity"] = 20;
            LevelStorage.ReconcileActiveIndex(history);
            var snap = LevelStorage.CollectSnapshots(history).Single();
            Assert(snap.Uid.Value == "same" && snap.GetInt("velocity", -1) == 15, "snapshot changed identity or content");
            Assert(!old.IsAlive && !old.TrySet("velocity", 90, out _), "old handle survived undo");
            LevelStorage.ReconcileActiveIndex(level);
            Assert(!old.IsAlive && LevelStorage.CollectSnapshots(level).Single().GetInt("velocity", -1) == 20,
                "redo revived the old handle or lost edits");
        }
    }
}
