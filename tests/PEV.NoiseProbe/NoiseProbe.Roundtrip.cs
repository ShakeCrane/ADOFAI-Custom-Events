using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ADOFAI;
using PEV.Model;
using PEV.Registry;
using PEV.Storage;
using UnityEngine;

namespace PEV.Tests
{
    public sealed partial class NoiseProbe : MonoBehaviour
    {
        private sealed class RoundtripCase
        {
            internal string Id;
            internal string Kind;
            internal List<KeyValuePair<string, object>> Params;

            internal RoundtripCase(string id, string kind, params object[] namesAndValues)
            {
                Id = id;
                Kind = kind;
                Params = new List<KeyValuePair<string, object>>();
                for (int i = 0; i + 1 < namesAndValues.Length; i += 2)
                    Params.Add(new KeyValuePair<string, object>((string)namesAndValues[i], namesAndValues[i + 1]));
            }
        }

        private static List<RoundtripCase> OfficialRoundtripCases()
        {
            return new List<RoundtripCase>
            {
                new RoundtripCase("pev.black-hole", "decoration",
                    "distortion", 1.65f),
                new RoundtripCase("pev.camera-warp", "action",
                    "strength", 1.35f, "ease", "InOutQuad", "color", "80c0ff"),
                new RoundtripCase("pev.color-grading", "action",
                    "exposure", 0.75f, "contrast", 0.25f),
                new RoundtripCase("pev.noise-field", "decoration",
                    "shape", "Circle", "coastWidth", 0.8f, "animationSpeed", 0.25f),
                new RoundtripCase("pev.noise-field-state", "action",
                    "action", "WarnThenActive", "warningDuration", 1.35f),
                new RoundtripCase("pev.pulse", "action",
                    "duration", 5.5f, "color", "ff8800"),
                new RoundtripCase("pev.screen-shake", "action",
                    "strength", 2.25f),
                new RoundtripCase("pev.video", "decoration",
                    "speed", 1.75f, "start", 1.5f, "loop", true, "muted", false)
            };
        }

        private IEnumerator AllRoundtrip()
        {
            var cases = OfficialRoundtripCases();
            var expectedIds = cases.Select(c => c.Id).ToArray();
            string dir = Loc("all-roundtrip");
            Directory.CreateDirectory(dir);
            string chart = Path.Combine(dir, "level.adofai");
            File.WriteAllText(chart, new LevelData().Encode(), Utf8NoBom);
            _editor.OpenLevel(chart);
            yield return Ready();
            yield return WaitUntil(() => expectedIds.All(id => EventRegistry.TryGetById(id, out _)), 10f);
            foreach (var id in expectedIds) Require(EventRegistry.TryGetById(id, out _), "registered " + id);

            var uids = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in cases)
            {
                Require(EventRegistry.TryGetById(item.Id, out var manifest), "official manifest " + item.Id);
                _editor.DeselectAllDecorations();
                _editor.SelectFloor(_editor.floors[Math.Min(1, _editor.floors.Count - 1)], false);
                _editor.AddEventAtSelected(EventRegistry.GetVirtualType(item.Id));
                yield return null;
                var row = FindOnlyRow(item.Id);
                Require(row != null, "all-roundtrip added " + item.Id);
                Require(LevelStorage.TryGetData(row, out var data) && !data.IsPlaceholder &&
                        data.Id == item.Id && data.PackageId == manifest.PackageId && data.Version == "2.0.0",
                    "all-roundtrip bound non-placeholder " + item.Id + " package=" + manifest.PackageId);
                uids[item.Id] = data.Uid;
                bool decoration = manifest.DecorationBacked;
                Require(row.IsDecoration == decoration, "all-roundtrip carrier kind " + item.Id + " decoration=" + decoration);
                if (decoration)
                {
                    Require(row.eventType == manifest.NativeDecorationType,
                        "all-roundtrip native family " + row.eventType + " for " + item.Id);
                    var nativeDeco = scrDecorationManager.GetDecoration(row);
                    Require(nativeDeco != null && nativeDeco.gameObject.activeInHierarchy && nativeDeco.isActiveAndEnabled,
                        "all-roundtrip native decoration active " + item.Id);
                    Require(string.IsNullOrEmpty(row.GetString("decorationImage")),
                        "all-roundtrip decorationImage remains player-owned/empty " + item.Id);
                }
                else
                {
                    Require(row.eventType == EventRegistry.GetVirtualType(item.Id),
                        "all-roundtrip action type " + row.eventType + " for " + item.Id);
                }
                SetParams(row, "all-roundtrip-" + item.Id, item.Params);
                yield return null;
                row = FindOnlyRow(item.Id);
                Require(LevelStorage.TryGetData(row, out var after) && after.Uid == uids[item.Id],
                    "all-roundtrip UID stable after set " + item.Id);
                RequireEffective("all-roundtrip live " + item.Id, row, item.Params);
                if (decoration) AssertNoProtocolToken(row, "all-roundtrip live " + item.Id);
            }
            _editor.DeselectAllDecorations();
            yield return null;
            _editor.SaveState();
            _editor.SaveLevel();
            yield return new WaitForSecondsRealtime(0.5f);
            string savedText = File.ReadAllText(chart, Encoding.UTF8);
            Write("saved_len=" + savedText.Length);
            Require(savedText.Length > 100, "chart saved");
            Require(savedText.IndexOf("pev3:", StringComparison.Ordinal) >= 0, "all-roundtrip saved chart uses pev3 carriers");
            var expectedSaved = cases.Select(item => new SavedInstance
            {
                Id = item.Id, Kind = item.Kind, Uid = uids[item.Id], Tag = "", Expected = item.Params
            }).ToList();
            AssertSavedInstances("all-roundtrip-saved", chart, expectedSaved);

            _editor.OpenLevel(chart);
            yield return Ready();
            yield return WaitUntil(() => expectedIds.All(id => EventRegistry.TryGetById(id, out _)), 8f);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in cases)
            {
                var row = FindOnlyRow(item.Id);
                Require(row != null, "roundtrip reloaded " + item.Id);
                var manifest = FindManifest(item.Id);
                Require(manifest != null, "roundtrip manifest available " + item.Id);
                Require(LevelStorage.TryGetData(row, out var data) && !data.IsPlaceholder,
                    "roundtrip non-placeholder " + item.Id);
                Require(data.Id == item.Id && data.PackageId == manifest.PackageId && data.Version == "2.0.0",
                    "roundtrip identity/package/version " + item.Id + " pkg=" + data.PackageId + " v=" + data.Version);
                Require(data.Uid == uids[item.Id], "roundtrip UID preserved " + item.Id);
                seen.Add(data.Id);
                Require(row.IsDecoration == (item.Kind == "decoration"), "roundtrip carrier kind " + item.Id);
                if (item.Kind == "decoration")
                {
                    Require(row.eventType == manifest.NativeDecorationType,
                        "roundtrip real family " + row.eventType + " for " + item.Id);
                    var nativeDeco = scrDecorationManager.GetDecoration(row);
                    Require(nativeDeco != null && nativeDeco.gameObject.activeInHierarchy && nativeDeco.isActiveAndEnabled,
                        "roundtrip native decoration active after reopen " + item.Id);
                    AssertNoProtocolToken(row, "roundtrip reopened " + item.Id);
                }
                else
                {
                    Require(row.eventType == EventRegistry.GetVirtualType(item.Id) && !row.IsDecoration,
                        "roundtrip action restored native type " + row.eventType + " for " + item.Id);
                }
                RequireEffective("roundtrip reopened " + item.Id, row, item.Params);
            }
            foreach (var id in expectedIds) Require(seen.Contains(id), "roundtrip reloaded " + id);

            string unpackDir;
            var names = ExportAndUnpack("all-roundtrip", out unpackDir);
            foreach (var name in new[] { "BlackHole.event", "CameraWarp.event", "ColorGrading.event", "NoiseField.event",
                "Pulse.event", "ScreenShake.event", "Video.event" })
                Require(names.Contains(name), "roundtrip exported archive includes " + name);
            string exportedMain = Path.Combine(unpackDir, "main.adofai");
            AssertSavedInstances("all-roundtrip-export", exportedMain, expectedSaved);
            Write("ALL_ROUNDTRIP_DONE");
            yield break;
        }
    }
}
