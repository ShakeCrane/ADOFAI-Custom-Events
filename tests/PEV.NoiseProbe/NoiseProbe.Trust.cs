using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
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
        private static readonly string[] TrustOfficialIds =
        {
            "pev.black-hole", "pev.camera-warp", "pev.color-grading", "pev.noise-field",
            "pev.noise-field-state", "pev.pulse", "pev.screen-shake", "pev.video"
        };

        private static object GetTrustGate()
        {
            var field = typeof(PEV.Core.Plugin).GetField("Trust", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            return field.GetValue(null);
        }

        private static object InvokeTrust(object gate, string name, params object[] args)
        {
            var method = gate.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (method == null) throw new MissingMethodException("PEV.Core.TrustGate." + name);
            return method.Invoke(gate, args);
        }

        private static List<object> TrustEnumerable(object gate, string property)
        {
            var value = ReadMember(gate, property) as IEnumerable;
            var list = new List<object>();
            if (value != null) foreach (var item in value) if (item != null) list.Add(item);
            return list;
        }

        private static void ReloadChartAfterTrustChange()
        {
            var type = typeof(PEV.Core.Plugin).Assembly.GetType("PEV.Loading.ChartPackages", true);
            var method = type.GetMethod("ReloadCurrentChartAfterTrustChange",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (method == null) throw new MissingMethodException("PEV.Loading.ChartPackages.ReloadCurrentChartAfterTrustChange");
            method.Invoke(null, null);
        }

        private static bool TrustFileContains(string sha)
        {
            string path = Environment.GetEnvironmentVariable("PEV_NOISE_PROBE_TRUST_STORE");
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            var root = ReadJson(path);
            var trusted = root["trusted"] as JObject;
            return trusted != null && trusted[sha] != null;
        }

        private IEnumerator TrustRevoke()
        {
            string dir = Loc("trust-revoke");
            Directory.CreateDirectory(dir);
            string chart = Path.Combine(dir, "level.adofai");
            File.WriteAllText(chart, new LevelData().Encode(), Utf8NoBom);
            _editor.OpenLevel(chart);
            yield return Ready();
            yield return WaitUntil(() => TrustOfficialIds.All(id => EventRegistry.TryGetById(id, out _)), 10f);
            foreach (var id in TrustOfficialIds) Require(EventRegistry.TryGetById(id, out _), "trust initial registered " + id);

            var uids = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var id in TrustOfficialIds)
            {
                Require(EventRegistry.TryGetById(id, out var manifest), "trust manifest " + id);
                _editor.DeselectAllDecorations();
                _editor.SelectFloor(_editor.floors[Math.Min(1, _editor.floors.Count - 1)], false);
                _editor.AddEventAtSelected(EventRegistry.GetVirtualType(id));
                yield return null;
                var row = FindOnlyRow(id);
                Require(LevelStorage.TryGetData(row, out var data) && !data.IsPlaceholder,
                    "trust initial row non-placeholder " + id);
                uids[id] = data.Uid;
            }
            _editor.DeselectAllDecorations();
            _editor.SaveState();
            _editor.SaveLevel();
            yield return new WaitForSecondsRealtime(0.5f);
            Require(File.Exists(chart) && File.ReadAllText(chart).IndexOf("pev3:", StringComparison.Ordinal) >= 0,
                "trust probe chart saved with native rows");
            Require(File.ReadAllText(chart).IndexOf("pev2:", StringComparison.Ordinal) < 0,
                "trust probe chart has no withdrawn legacy carriers");

            object gate = GetTrustGate();
            var records = TrustEnumerable(gate, "TrustedRecords");
            Require(records.Count == 4, "trust store preloaded four native packages, got " + records.Count);
            var targetRecord = records.FirstOrDefault(r => string.Equals(ReadMember(r, "PackageId") as string, "pev.noise-field", StringComparison.Ordinal));
            Require(targetRecord != null, "trust record for pev.noise-field exists");
            string targetSha = ReadMember(targetRecord, "Sha256") as string;
            Require(!string.IsNullOrEmpty(targetSha) && targetSha.Length == 64, "target SHA-256 is 64-hex");
            Require((bool)InvokeTrust(gate, "IsTrusted", targetSha), "target trusted before revoke");
            var activeBefore = LoadedPackages();
            Require(activeBefore.Count(p => p.NativeModule != null) == 4,
                "four native modules active before revoke, got " + activeBefore.Count(p => p.NativeModule != null));
            Require(TrustFileContains(targetSha), "trusted-modules.json contains target before revoke");
            Write("trust_target_sha=" + targetSha);

            bool revoked = (bool)InvokeTrust(gate, "Revoke", targetSha);
            Require(revoked, "TrustGate.Revoke(target) returns true");
            Require(!(bool)InvokeTrust(gate, "IsTrusted", targetSha), "target untrusted in memory after revoke");
            Require(TrustEnumerable(gate, "TrustedRecords").Count == 3, "three trust records remain after revoke");
            Require(!TrustFileContains(targetSha), "trusted-modules.json removes target after revoke");
            Write("trust_revoke_warning=" + ReadMember(gate, "HasRevokedActiveWarning"));

            // Actual production reload path (also used by the trust prompt). It saves the current
            // document and reopens it, so package selection must now reject the revoked native provider.
            ReloadChartAfterTrustChange();
            yield return Ready();
            yield return WaitUntil(() =>
            {
                var pendingNow = TrustEnumerable(gate, "Pending");
                return pendingNow.Count == 1 && LoadedPackages().All(p => p.PackageId != "pev.noise-field");
            }, 8f);
            yield return new WaitForSecondsRealtime(0.5f);

            var activeRevoked = LoadedPackages();
            Require(activeRevoked.All(p => p.PackageId != "pev.noise-field"),
                "revoked provider package is not active after reload");
            Require(activeRevoked.Count(p => p.NativeModule != null) == 3,
                "remaining three native modules stay active, got " + activeRevoked.Count(p => p.NativeModule != null));
            var pending = TrustEnumerable(gate, "Pending");
            Require(pending.Count == 1, "revoked target queued exactly one pending request, got " + pending.Count);
            Require(string.Equals(ReadMember(pending[0], "Sha256") as string, targetSha, StringComparison.OrdinalIgnoreCase),
                "pending request SHA equals revoked target");
            Require((bool)ReadMember(pending[0], "UsedByChart"), "pending request knows current chart uses target");
            Require(!(bool)InvokeTrust(gate, "IsTrusted", targetSha), "target still untrusted after reload");
            Require(!EventRegistry.TryGetById("pev.noise-field", out _) && !EventRegistry.TryGetById("pev.noise-field-state", out _),
                "revoked NoiseField event types are not registered after reload");
            foreach (var other in new[] { "pev.black-hole", "pev.camera-warp", "pev.color-grading", "pev.pulse", "pev.screen-shake", "pev.video" })
                Require(EventRegistry.TryGetById(other, out _), "trusted event still registered after revoke reload: " + other);
            foreach (var id in new[] { "pev.noise-field", "pev.noise-field-state" })
            {
                var row = FindOnlyRow(id);
                Require(LevelStorage.TryGetData(row, out var data) && data.IsPlaceholder,
                    "revoked row demoted to read-only placeholder " + id);
                Require(data.Uid == uids[id], "revoked placeholder preserves UID " + id);
                Require(data.Version == "2.0.0", "revoked placeholder preserves payload version " + id);
            }
            var stillLive = FindOnlyRow("pev.black-hole");
            Require(LevelStorage.TryGetData(stillLive, out var stillData) && !stillData.IsPlaceholder,
                "other native row remains live after partial revoke");
            Require(!TrustFileContains(targetSha), "trusted-modules.json stays without target after revoked reload");
            Write("trust_after_revoke=activeNative=3 pending=1 targetRegistered=false targetRows=2 placeholders");

            // There is no separate public "reapprove" API in Core. Production OnGUI calls
            // TrustGate.ApprovePermanently(PendingRequest); use that exact internal path by reflection.
            var reapproveMethod = gate.GetType().GetMethod("ApprovePermanently", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Require(reapproveMethod != null, "TrustGate.ApprovePermanently(PendingRequest) exists");
            var pendingAgain = TrustEnumerable(gate, "Pending");
            Require(pendingAgain.Count == 1, "one pending request available for reapproval");
            bool approved = (bool)reapproveMethod.Invoke(gate, new[] { pendingAgain[0] });
            Require(approved, "reapproval through TrustGate.ApprovePermanently succeeds");
            Require((bool)InvokeTrust(gate, "IsTrusted", targetSha), "target trusted in memory after reapproval");
            Require(TrustEnumerable(gate, "Pending").Count == 0, "pending queue empty after reapproval");
            Require(TrustEnumerable(gate, "TrustedRecords").Count == 4, "four permanent trust records after reapproval");
            Require(TrustFileContains(targetSha), "trusted-modules.json persists reapproved target");
            Write("trust_reapprove_path=PEV.Core.TrustGate.ApprovePermanently(PendingRequest) via reflection (same internal method as production prompt; no separate public reapprove API)");

            ReloadChartAfterTrustChange();
            yield return Ready();
            yield return WaitUntil(() =>
            {
                var active = LoadedPackages();
                return active.Any(p => p.PackageId == "pev.noise-field" && p.NativeModule != null) &&
                       TrustEnumerable(gate, "Pending").Count == 0;
            }, 8f);
            yield return new WaitForSecondsRealtime(0.5f);

            var activeRestored = LoadedPackages();
            Require(activeRestored.Any(p => p.PackageId == "pev.noise-field" && p.NativeModule != null),
                "reapproved NoiseField package active in editor");
            Require(activeRestored.Count(p => p.NativeModule != null) == 4,
                "all four native modules active after reapproval reload, got " + activeRestored.Count(p => p.NativeModule != null));
            foreach (var id in TrustOfficialIds)
            {
                Require(EventRegistry.TryGetById(id, out _), "event registered after reapproval: " + id);
                var row = FindOnlyRow(id);
                Require(LevelStorage.TryGetData(row, out var data) && !data.IsPlaceholder,
                    "row recovered non-placeholder after reapproval " + id);
                Require(data.Uid == uids[id], "UID preserved through revoke/reapprove cycle " + id);
            }
            Require((bool)InvokeTrust(gate, "IsTrusted", targetSha), "target trusted after final reload");
            Require(TrustEnumerable(gate, "TrustedRecords").Count == 4, "four trust records after final reload");
            Require(TrustFileContains(targetSha), "trusted-modules.json contains target after final reload");
            Write("trust_after_reapprove=activeNative=4 pending=0 allEventsRegistered=true uidPreserved=true");
            Write("TRUST_REVOKE_DONE");
            yield break;
        }
    }
}
