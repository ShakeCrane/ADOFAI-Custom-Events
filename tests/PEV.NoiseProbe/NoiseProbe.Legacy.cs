using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ADOFAI;
using Newtonsoft.Json.Linq;
using PEV.Model;
using PEV.Registry;
using PEV.Storage;
using UnityEngine;

namespace PEV.Tests
{
    public sealed partial class NoiseProbe : MonoBehaviour
    {
        private sealed class LegacyCase
        {
            internal string Id;
            internal string Uid;
            internal string Tag;
            internal bool Decoration;
            internal List<KeyValuePair<string, object>> Params;

            internal LegacyCase(string id, string uid, bool decoration, string tag, params object[] namesAndValues)
            {
                Id = id;
                Uid = uid;
                Decoration = decoration;
                Tag = tag ?? string.Empty;
                Params = new List<KeyValuePair<string, object>>();
                for (int i = 0; i + 1 < namesAndValues.Length; i += 2)
                    Params.Add(new KeyValuePair<string, object>((string)namesAndValues[i], namesAndValues[i + 1]));
            }
        }

        private static List<LegacyCase> LegacyCases()
        {
            return new List<LegacyCase>
            {
                new LegacyCase("pev.black-hole", "legacy-v2-black-hole", true, "legacy-bh",
                    "distortion", 1.65f),
                new LegacyCase("pev.camera-warp", "legacy-v2-camera-warp", false, "",
                    "strength", 1.35f),
                new LegacyCase("pev.color-grading", "legacy-v2-color-grading", false, "",
                    "exposure", 0.75f),
                new LegacyCase("pev.noise-field", "legacy-v2-noise-field", true, "legacy-nf",
                    "coastWidth", 0.8f, "invert", true),
                new LegacyCase("pev.noise-field-state", "legacy-v2-noise-field-state", false, "",
                    "action", "WarnThenActive", "warningDuration", 1.35f),
                new LegacyCase("pev.pulse", "legacy-v2-pulse", false, "",
                    "duration", 5.5f, "color", "ff8800"),
                new LegacyCase("pev.screen-shake", "legacy-v2-screen-shake", false, "",
                    "strength", 2.25f),
                new LegacyCase("pev.video", "legacy-v2-video", true, "legacy-video",
                    "speed", 1.75f)
            };
        }

        private static string LegacyPackageId(string eventId)
        {
            return eventId == "pev.noise-field-state" ? "pev.noise-field" : eventId;
        }

        private static string LegacyPayload(LegacyCase item, string dataVersion)
        {
            var parameters = new JObject();
            foreach (var pair in item.Params)
                parameters[pair.Key] = pair.Value is float f ? new JValue(f) :
                    (pair.Value is bool b ? new JValue(b) : new JValue(Convert.ToString(pair.Value)));
            var payload = new JObject
            {
                ["s"] = 2,
                ["id"] = item.Id,
                ["pkg"] = LegacyPackageId(item.Id),
                ["v"] = dataVersion,
                ["uid"] = item.Uid,
                ["p"] = parameters
            };
            return payload.ToString(Newtonsoft.Json.Formatting.None);
        }

        private static JObject BuildLegacyChart(List<LegacyCase> cases, JObject fixture, string dataVersion)
        {
            var root = JObject.Parse(new LevelData().Encode());
            var actions = new JArray();
            var decorations = new JArray();
            foreach (var item in cases)
            {
                string json = LegacyPayload(item, dataVersion);
                if (item.Decoration)
                {
                    // Actual v2 carrier format: virtual decorationImage marker + pev2 JSON in
                    // maskingTarget. The user tag lives in the native tag field and must survive.
                    decorations.Add(new JObject
                    {
                        ["floor"] = 1,
                        ["eventType"] = "AddDecoration",
                        ["decorationImage"] = "pev/" + item.Id,
                        ["tag"] = item.Tag,
                        ["maskingTarget"] = "pev2:" + json,
                        ["position"] = new JArray(0, 0),
                        ["relativeTo"] = "Tile",
                        ["scale"] = new JArray(100, 100),
                        ["imageSmoothing"] = false,
                        ["depth"] = -1
                    });
                }
                else
                {
                    // Actual v2 action carrier format: vanilla EditorComment with @PEV2 payload.
                    actions.Add(new JObject
                    {
                        ["floor"] = 1,
                        ["eventType"] = "EditorComment",
                        ["comment"] = "@PEV2 " + json
                    });
                }
            }
            root["actions"] = actions;
            root["decorations"] = decorations;

            var packages = new JArray();
            var sourcePackages = fixture["packages"] as JArray;
            if (sourcePackages == null) throw new InvalidDataException("legacy fixture has no packages array");
            foreach (var token in sourcePackages)
            {
                if (!(token is JObject package)) throw new InvalidDataException("legacy fixture package is not an object");
                string packageId = (string)package["packageId"];
                string version = (string)package["version"] ?? "2.0.0";
                string file = (string)package["file"];
                string sha = (string)package["sha256"] ?? string.Empty;
                string content = (string)package["contentSha256V1"] ?? string.Empty;
                var entry = new JObject
                {
                    ["packageId"] = packageId,
                    ["version"] = version,
                    ["file"] = file
                };
                if (sha.Length > 0) entry["sha256"] = sha;
                if (content.Length > 0) entry["contentSha256V1"] = content;
                packages.Add(entry);
            }
            root["pev"] = new JObject
            {
                ["schema"] = 2,
                ["packages"] = packages
            };
            return root;
        }

        private static string Sha256Hex(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }

        private static void VerifyLegacyFingerprints(JObject fixture)
        {
            foreach (var token in (JArray)fixture["packages"])
            {
                string packageId = (string)token["packageId"];
                string sha = (string)token["sha256"] ?? string.Empty;
                string content = (string)token["contentSha256V1"] ?? string.Empty;
                EventManifest manifest = EventRegistry.All.FirstOrDefault(m => m.PackageId == packageId);
                Require(manifest != null, "candidate manifest present for legacy lock " + packageId);
                if (content.Length > 0)
                {
                    Require(content.Length == 64 && content.All(Uri.IsHexDigit), "legacy fixture content hash is 64-hex " + packageId);
                    bool declared = manifest.LegacyContentSha256V1.Any(hash =>
                        string.Equals(hash, content, StringComparison.OrdinalIgnoreCase));
                    Require(declared, "old content fingerprint listed by candidate provider " + packageId);
                    Write("legacy_fingerprint=" + packageId + " kind=contentSha256V1 sha256=" + content + " declaredByCandidate=true");
                }
                else if (sha.Length > 0)
                {
                    Require(sha.Length == 64 && sha.All(Uri.IsHexDigit), "legacy fixture assembly hash is 64-hex " + packageId);
                    bool declared = manifest.LegacyAssemblySha256V1.Any(hash =>
                        string.Equals(hash, sha, StringComparison.OrdinalIgnoreCase));
                    Require(declared, "old assembly fingerprint listed by candidate provider " + packageId);
                    Write("legacy_fingerprint=" + packageId + " kind=assemblySha256V1 sha256=" + sha + " declaredByCandidate=true");
                }
                else
                {
                    // v2.0.0 wrote script locks as packageId/version/file only; there was no
                    // assembly or content digest to check. Do not pretend this is cryptographic.
                    Write("legacy_fingerprint=" + packageId + " kind=v20-script-unhashed byOldFormat=true");
                }
            }
        }

        private static void VerifyLegacyRestored(string step, List<LegacyCase> cases)
        {
            int restored = 0;
            foreach (var item in cases)
            {
                var rows = RowsWithId(item.Id);
                Require(rows.Count == 1, "legacy " + step + " unique row " + item.Id + " count=" + rows.Count);
                var row = rows[0];
                Require(LevelStorage.TryGetData(row, out var data) && !data.IsPlaceholder,
                    "legacy " + step + " restored non-placeholder " + item.Id);
                Require(data.Id == item.Id && data.Uid == item.Uid && data.Version == "2.0.0",
                    "legacy " + step + " identity/UID/version preserved " + item.Id + " uid=" + data.Uid + " v=" + data.Version);
                var manifest = FindManifest(item.Id);
                Require(manifest != null && data.PackageId == manifest.PackageId,
                    "legacy " + step + " provider package matched old lock " + item.Id + " pkg=" + data.PackageId);
                Require(TryCreateMutation(row, out _, out var boundManifest) && boundManifest != null &&
                        boundManifest.Id == item.Id,
                    "legacy " + step + " live mutation/provider bound " + item.Id);
                RequireEffective("legacy " + step + " " + item.Id, row, item.Params);
                if (item.Decoration)
                {
                    Require(row.IsDecoration && row.eventType == manifest.NativeDecorationType,
                        "legacy " + step + " real native decoration family " + row.eventType + " for " + item.Id);
                    Require(string.IsNullOrEmpty(row.GetString("decorationImage")),
                        "legacy " + step + " virtual decorationImage cleared live " + item.Id);
                    Require(string.IsNullOrEmpty(row.GetString("maskingTarget")),
                        "legacy " + step + " virtual pev2 maskingTarget cleared live " + item.Id);
                    string tag = row.GetString("tag") ?? string.Empty;
                    Require(tag == item.Tag, "legacy " + step + " user tag preserved live " + item.Id + "=" + tag);
                    Require(tag.IndexOf("pev3:", StringComparison.Ordinal) < 0 && tag.IndexOf("pev2:", StringComparison.Ordinal) < 0,
                        "legacy " + step + " live tag has no protocol token " + item.Id);
                    var deco = scrDecorationManager.GetDecoration(row);
                    Require(deco != null && deco.gameObject.activeInHierarchy,
                        "legacy " + step + " native decoration active " + item.Id);
                }
                else
                {
                    Require(!row.IsDecoration && row.eventType == EventRegistry.GetVirtualType(item.Id),
                        "legacy " + step + " action restored to real native execution type " + row.eventType + " for " + item.Id);
                }
                restored++;
            }
            Write("legacy_restored_" + step + "=" + restored + "/" + cases.Count);
        }

        private static void AssertLegacySaved(string label, string path, List<LegacyCase> cases)
        {
            var expected = cases.Select(item => new SavedInstance
            {
                Id = item.Id, Kind = item.Decoration ? "decoration" : "action",
                Uid = item.Uid, Tag = item.Tag, Expected = item.Params
            }).ToList();
            AssertSavedInstances(label, path, expected);

            var root = ReadJson(path);
            var decorations = root["decorations"] as JArray;
            Require(decorations != null && decorations.Count == 3, label + " saved decorations count==3");
            foreach (var token in decorations)
            {
                Require(string.IsNullOrEmpty((string)token["decorationImage"] ?? string.Empty),
                    label + " saved decorationImage empty for " + (string)token["eventType"]);
                Require(string.IsNullOrEmpty((string)token["maskingTarget"] ?? string.Empty),
                    label + " saved maskingTarget empty for " + (string)token["eventType"]);
                Require(((string)token["tag"] ?? string.Empty).IndexOf("pev3:", StringComparison.Ordinal) >= 0,
                    label + " saved tag carries pev3 token for " + (string)token["eventType"]);
            }
            var actions = root["actions"] as JArray;
            Require(actions != null && actions.Count == 5, label + " saved actions count==5");
            foreach (var token in actions)
            {
                Require((string)token["eventType"] == "EditorComment" &&
                        ((string)token["comment"] ?? string.Empty).StartsWith("@PEV2 ", StringComparison.Ordinal),
                    label + " saved action remains vanilla EditorComment @PEV2 carrier");
            }
            var lockRoot = root["pev"] as JObject;
            var lockPackages = lockRoot != null ? lockRoot["packages"] as JArray : null;
            Require(lockRoot != null && (int?)lockRoot["schema"] == 2 && lockPackages != null && lockPackages.Count == 7,
                label + " saved pev lock schema2 has all seven packages");
            foreach (var token in lockPackages)
            {
                string packageId = (string)token["packageId"];
                string version = (string)token["version"];
                string sha = (string)token["sha256"] ?? string.Empty;
                string content = (string)token["contentSha256V1"] ?? string.Empty;
                var manifest = EventRegistry.All.FirstOrDefault(m => m.PackageId == packageId);
                Require(manifest != null && version == "2.0.0", label + " saved lock version2.0.0 for " + packageId);
                Require(!string.IsNullOrEmpty((string)token["file"]), label + " saved lock file recorded for " + packageId);
                if (!string.IsNullOrEmpty(manifest.AssemblySha256))
                    Require(string.Equals(sha, manifest.AssemblySha256, StringComparison.OrdinalIgnoreCase),
                        label + " saved native lock refreshed to candidate AssemblySha256 for " + packageId);
                Require(content.Length == 64 && content.All(Uri.IsHexDigit),
                    label + " saved lock carries candidate contentSha256V1 for " + packageId);
            }
        }

        private IEnumerator LegacyMigration()
        {
            string release = string.Equals(_mode, "legacy-v20", StringComparison.Ordinal) ? "2.0.0" : "2.1.0";
            string fixtureName = string.Equals(_mode, "legacy-v20", StringComparison.Ordinal) ? "legacy-v20.json" : "legacy-v21.json";
            string fixturePath = Loc(fixtureName);
            Require(File.Exists(fixturePath), "legacy fixture present at " + fixturePath +
                    " (generated by tools/test_noise_probe.ps1 from actual dist/release-" + release + " packages; synthetic old-format fixture, NOT a chart saved by the old runtime)");
            var fixture = ReadJson(fixturePath);
            Require((string)fixture["release"] == release, "legacy fixture release==" + release);
            string origin = (string)fixture["origin"] ?? string.Empty;
            Require(origin.IndexOf("NOT saved by", StringComparison.OrdinalIgnoreCase) >= 0,
                "legacy fixture explicitly declares synthetic derivation");
            Write("legacy_fixture=" + fixturePath);
            Write("legacy_fixture_origin=" + origin);
            Write("legacy_fixture_note=SYNTHETIC old-format carrier/lock fixture derived from actual dist/release-" +
                  release + " fingerprints; NOT saved by the old runtime and not represented as old-runtime output");
            var fixturePackages = fixture["packages"] as JArray;
            Require(fixturePackages != null && fixturePackages.Count == 7, "legacy fixture contains all seven actual old package fingerprints");
            var cases = LegacyCases();

            string dir = Loc(_mode);
            Directory.CreateDirectory(dir);
            string chart = Path.Combine(dir, "level.adofai");
            var root = BuildLegacyChart(cases, fixture, "2.0.0");
            byte[] input = Utf8NoBom.GetBytes(root.ToString(Newtonsoft.Json.Formatting.Indented));
            File.WriteAllBytes(chart, input);
            string inputText = Utf8NoBom.GetString(input);
            Require(inputText.IndexOf("pev2:", StringComparison.Ordinal) >= 0 &&
                    inputText.IndexOf("\"pev/", StringComparison.Ordinal) >= 0,
                "legacy fixture input contains v2 pev2 carriers and pev/ virtual images");
            Write("legacy_input_bytes=" + input.Length + " sha256=" + Sha256Hex(input));

            _editor.OpenLevel(chart);
            yield return Ready();
            yield return WaitUntil(() => cases.All(c => EventRegistry.TryGetById(c.Id, out _)), 10f);
            foreach (var item in cases) Require(EventRegistry.TryGetById(item.Id, out _), "legacy registered " + item.Id);
            VerifyLegacyFingerprints(fixture);
            Require(File.ReadAllBytes(chart).SequenceEqual(input), "open of legacy chart did not rewrite old file");
            VerifyLegacyRestored("loaded-old-lock", cases);

            _editor.DeselectAllDecorations();
            yield return null;
            _editor.SaveState();
            _editor.SaveLevel();
            yield return new WaitForSecondsRealtime(0.5f);
            string backup = chart + ".pev3-migration.bak";
            Require(File.Exists(backup), "SaveLevel created " + Path.GetFileName(backup));
            Require(File.ReadAllBytes(backup).SequenceEqual(input),
                "migration backup is byte-identical to original old chart input");
            byte[] migrated = File.ReadAllBytes(chart);
            Require(!migrated.SequenceEqual(input), "SaveLevel wrote migrated chart different from old input");
            string migratedText = Utf8NoBom.GetString(migrated);
            Require(migratedText.IndexOf("pev2:", StringComparison.Ordinal) < 0 &&
                    migratedText.IndexOf("\"pev/", StringComparison.Ordinal) < 0,
                "migrated SaveLevel output contains no pev2:/pev/ virtual markers");
            Require(migratedText.IndexOf("pev3:", StringComparison.Ordinal) >= 0,
                "migrated SaveLevel output carries pev3 tokens");
            Write("legacy_backup=" + backup);
            Write("legacy_backup_sha256=" + Sha256Hex(File.ReadAllBytes(backup)) + " equals_input=true");
            AssertLegacySaved("migration-saved", chart, cases);

            _editor.OpenLevel(chart);
            yield return Ready();
            yield return WaitUntil(() => cases.All(c => EventRegistry.TryGetById(c.Id, out _)), 8f);
            VerifyLegacyRestored("reopened-migrated", cases);
            AssertLegacySaved("migration-reopened", chart, cases);
            Require(File.ReadAllBytes(backup).SequenceEqual(input), "migration backup untouched after reopening migrated chart");

            // (a) Backup failure: a directory occupies the fixed backup path, so File.Move(temp,
            // backup) fails inside ChartSave.Write. SaveLevel must return without touching the chart.
            string failChart = Path.Combine(dir, "legacy-backup-fail.adofai");
            string failBackup = failChart + ".pev3-migration.bak";
            File.WriteAllBytes(failChart, input);
            Directory.CreateDirectory(failBackup);
            _editor.OpenLevel(failChart);
            yield return Ready();
            yield return WaitUntil(() => cases.All(c => EventRegistry.TryGetById(c.Id, out _)), 8f);
            VerifyLegacyRestored("backup-fail-open", cases);
            _editor.DeselectAllDecorations();
            _editor.SaveState();
            _editor.SaveLevel();
            yield return new WaitForSecondsRealtime(0.5f);
            Require(File.ReadAllBytes(failChart).SequenceEqual(input),
                "backup failure left old chart byte-identical (SaveLevel did not truncate or overwrite it)");
            Require(Utf8NoBom.GetString(File.ReadAllBytes(failChart)).IndexOf("pev2:", StringComparison.Ordinal) >= 0,
                "backup failure preserved old pev2 chart content on disk");
            Require(Directory.Exists(failBackup), "backup failure simulated by occupying .pev3-migration.bak with a directory");
            string[] failTemps = Directory.GetFiles(dir, "legacy-backup-fail.adofai.*.tmp");
            Require(failTemps.Length == 0, "backup failure cleaned temporary backup file(s)");
            Write("legacy_backup_failure=blocked_by_directory expected_exception=PEV migration backup failed; chart was not written disk_unchanged=true");

            // (b) SaveAs: keep the old source file untouched and write migrated content to a new path.
            string saveSource = Path.Combine(dir, "legacy-saveas-source.adofai");
            string saveTarget = Path.Combine(dir, "legacy-saveas-copy.adofai");
            Require(!File.Exists(saveTarget), "SaveAs target absent before test");
            File.WriteAllBytes(saveSource, input);
            _editor.OpenLevel(saveSource);
            yield return Ready();
            yield return WaitUntil(() => cases.All(c => EventRegistry.TryGetById(c.Id, out _)), 8f);
            VerifyLegacyRestored("saveas-open", cases);
            Require(File.ReadAllBytes(saveSource).SequenceEqual(input), "SaveAs source is old input before command");
            _editor.DeselectAllDecorations();
            _editor.SaveState();
            _editor.SaveLevelAs(false, saveTarget);
            float saveStarted = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - saveStarted < 10f &&
                   (!File.Exists(saveTarget) || new FileInfo(saveTarget).Length == 0))
                yield return null;
            yield return Ready();
            yield return new WaitForSecondsRealtime(0.3f);
            Require(File.Exists(saveTarget) && new FileInfo(saveTarget).Length > 0, "SaveAs created migrated target file");
            Require(File.ReadAllBytes(saveSource).SequenceEqual(input), "SaveAs left old source file byte-identical");
            Require(Utf8NoBom.GetString(File.ReadAllBytes(saveSource)).IndexOf("pev2:", StringComparison.Ordinal) >= 0,
                "SaveAs old source still contains original pev2 carrier text");
            Require(!File.Exists(saveSource + ".pev3-migration.bak"), "SaveAs did not rewrite or backup old source in place");
            string saveTargetText = Utf8NoBom.GetString(File.ReadAllBytes(saveTarget));
            Require(saveTargetText.IndexOf("pev2:", StringComparison.Ordinal) < 0 &&
                    saveTargetText.IndexOf("\"pev/", StringComparison.Ordinal) < 0 &&
                    saveTargetText.IndexOf("pev3:", StringComparison.Ordinal) >= 0,
                "SaveAs target uses migrated pev3 carriers with old virtual markers removed");
            Write("legacy_save_as=old_source_bytes_preserved=true target_migrated=true source_backup_absent=true");
            AssertLegacySaved("saveas-target", saveTarget, cases);
            _editor.OpenLevel(saveTarget);
            yield return Ready();
            yield return WaitUntil(() => cases.All(c => EventRegistry.TryGetById(c.Id, out _)), 8f);
            VerifyLegacyRestored("saveas-reopened-target", cases);
            Require(File.ReadAllBytes(saveSource).SequenceEqual(input), "SaveAs source remains old bytes after reopening target");
            Write(string.Equals(release, "2.0.0", StringComparison.Ordinal) ? "LEGACY_V20_DONE" : "LEGACY_V21_DONE");
            yield break;
        }
    }
}
