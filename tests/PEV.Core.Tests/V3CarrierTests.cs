using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using ADOFAI;
using PEV.Model;
using PEV.Storage;
using PEV.Core;
using PEV.Registry;
using PEV.Contracts.Storage;
using PEV.Contracts.Lifecycle;

namespace PEV.Core.Tests
{
    internal static partial class Program
    {
        private static void EnsureNativeCarrierInfo(LevelEventType type, EventManifest manifest)
        {
            InitReflection();
            var info = (LevelEventInfo)FormatterServices.GetUninitializedObject(typeof(LevelEventInfo));
            info.name = type.ToString();
            info.type = type;
            info.isDecoration = true;
            string key = DecorationParams.PanelKey(manifest, "velocity");
            info.propertiesInfo = new Dictionary<string, ADOFAI.PropertyInfo>
            {
                ["tag"] = MakeProp("tag", PropertyType.String, ""),
                ["maskingTarget"] = MakeProp("maskingTarget", PropertyType.String, ""),
                ["decorationImage"] = MakeProp("decorationImage", PropertyType.String, ""),
                [key] = MakeProp(key, PropertyType.Int, 5)
            };
            foreach (var property in info.propertiesInfo.Values) property.encode = true;
            GCS.levelEventTypeString[type] = info.name;
            GCS.levelEventsInfo[info.name] = info;
        }

        private static EventManifest V3Manifest(LevelEventType type)
        {
            var m = RegisterAuditManifest();
            m.Kind = EventKind.Decoration;
            m.NativeDecorationType = type;
            return m;
        }

        private static string V3PayloadJson(EventManifest m, string uid, string paramJson)
        {
            return "{\"id\":\"" + m.Id + "\",\"pkg\":\"" + m.PackageId + "\",\"v\":\"" + m.Version +
                "\",\"uid\":\"" + uid + "\",\"p\":{" + paramJson + "}}";
        }

        private static LevelData V3NewCarrier(LevelEventType type, out EventManifest manifest,
            out LevelEvent row, string userTag = "alpha beta", string uid = "v3u",
            string maskingTarget = "", string image = "", string paramJson = "\"velocity\":11")
        {
            manifest = V3Manifest(type);
            EnsureNativeCarrierInfo(type, manifest);
            string json = V3PayloadJson(manifest, uid, paramJson);
            string token = DecorationCarrier.PayloadPrefix + DecorationCarrier.EncodeBase64Url(json);
            string tag = string.IsNullOrEmpty(userTag) ? token : userTag + " " + token;
            row = new LevelEvent(1, type);
            row["tag"] = tag;
            row["maskingTarget"] = maskingTarget;
            row["decorationImage"] = image;
            var level = CreateMinimalLevelData();
            ((List<LevelEvent>)level.decorations).Add(row);
            return level;
        }

        private static Dictionary<string, object> V3Encode(LevelData level)
        {
            EncodePatch.Prefix(level);
            var rows = new List<Dictionary<string, object>>();
            foreach (var ev in level.decorations) if (ev != null) rows.Add(ev.Encode());
            var root = new Dictionary<string, object> { ["actions"] = new List<Dictionary<string, object>>(), ["decorations"] = rows };
            EncodePatch.Postfix(level, ref root);
            return root;
        }

        private static string V3Check(LevelEventType type, string userTag, string mask, string image)
        {
            var level = V3NewCarrier(type, out var m, out var row, userTag, "u-" + type, mask, image);
            var summary = LevelStorage.Restore(level);
            Assert(summary.Restored == 1 && !summary.Problems.Any(), "restore " + type + ": " + string.Join(";", summary.Problems));
            Assert(LevelStorage.TryGetData(row, out var data) && data.Uid == "u-" + type, "bound uid");
            Assert(row.GetString("tag") == userTag, "live tag not clean: " + row.GetString("tag"));
            Assert(LevelStorage.TryCreateSnapshot(row, out var snap, out _) && snap.Tag == userTag, "snapshot tag " + snap?.Tag);
            Assert(DecorationCarrier.TrySplitTag(row.GetString("tag"), out _, out _, out _) == false, "token remained in live tag");
            if (row.GetString("maskingTarget") != mask || row.GetString("decorationImage") != image)
                return "player fields changed on restore";
            var root = V3Encode(level);
            var decorated = (Dictionary<string, object>)((List<Dictionary<string, object>>)root["decorations"])[0];
            string savedTag = decorated["tag"] as string;
            string token = DecorationCarrier.Pack(data);
            string expected = string.IsNullOrEmpty(userTag) ? token : userTag + " " + token;
            if (savedTag != expected) return "encoded tag mismatch: " + savedTag;
            string savedMask = decorated.TryGetValue("maskingTarget", out var mv) ? mv as string : "";
            if (string.Equals(savedMask, token)) return "token polluted maskingTarget";
            // Round-trip through the encoded raw row exactly like a saved chart file.
            var decoded = new LevelEvent(1, type);
            decoded["tag"] = savedTag;
            decoded["maskingTarget"] = decorated["maskingTarget"] ?? "";
            decoded["decorationImage"] = decorated["decorationImage"] ?? "";
            var next = CreateMinimalLevelData();
            ((List<LevelEvent>)next.decorations).Add(decoded);
            var restored = LevelStorage.Restore(next);
            if (restored.Restored != 1 || !LevelStorage.TryGetData(decoded, out var d2) || d2.Uid != data.Uid)
                return "roundtrip uid changed: " + restored + " " + string.Join(";", restored.Problems);
            if (decoded.GetString("tag") != userTag) return "roundtrip tag unclean";
            if (!d2.Effective.TryGetValue("velocity", out var vel) || Convert.ToInt32(vel) != 11) return "roundtrip param lost";
            return null;
        }

        private static void RunV3CarrierTests()
        {
            Check("V3-01 four object families roundtrip with pev3 tag",
                () => { foreach (var type in new[] { LevelEventType.AddDecoration, LevelEventType.AddParticle, LevelEventType.AddText, LevelEventType.AddObject }) { ResetCoreState(); var r = V3Check(type, "alpha beta", "", ""); if (r != null) return type + ": " + r; } return null; });
            Check("V3-02 empty and unicode user tags survive",
                () => { var r = V3Check(LevelEventType.AddText, "", "", ""); if (r != null) return r; ResetCoreState(); return V3Check(LevelEventType.AddDecoration, "玩家 标签", "", ""); });
            Check("V3-03 maskingTarget and real decorationImage stay player-owned",
                () => V3Check(LevelEventType.AddDecoration, "mine", "player-mask-tag", "art/my-logo.png"));
            Check("V3-04 pev3 token is legal URL-safe unpadded base64 and restores user tags",
                () => {
                    var level = V3NewCarrier(LevelEventType.AddDecoration, out _, out var row, "one two", "codec");
                    Assert(LevelStorage.Restore(level).Restored == 1, "restore");
                    LevelStorage.TryGetData(row, out var data);
                    string token = DecorationCarrier.Pack(data);
                    if (!token.StartsWith("pev3:", StringComparison.Ordinal)) return "prefix";
                    for (int i = 5; i < token.Length; i++) { char c = token[i]; bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_'; if (!ok) return "bad char " + c; }
                    if (token.IndexOf('=') >= 0) return "padded";
                    if (DecorationCarrier.StripTagPayload("one two " + token) != "one two") return "strip";
                    return null;
                });
            Check("V3-05 legacy pev2 chart reads once and saves as pev3 with old fields cleared",
                () => {
                    var m = V3Manifest(LevelEventType.AddDecoration); EnsureNativeCarrierInfo(LevelEventType.AddDecoration, m);
                    var legacyBody = V3PayloadJson(m, "legacy-u", "\"velocity\":17");
                    var ev = new LevelEvent(1, LevelEventType.AddDecoration);
                    ev["decorationImage"] = DecorationCarrier.MarkerFor(m);
                    ev["maskingTarget"] = "pev2:" + legacyBody;
                    ev["tag"] = "old user";
                    var level = CreateMinimalLevelData(); ((List<LevelEvent>)level.decorations).Add(ev);
                    var summary = LevelStorage.Restore(level);
                    if (summary.Restored != 1) return "legacy restore " + string.Join(";", summary.Problems);
                    if (ev.GetString("decorationImage") != "" || ev.GetString("maskingTarget") != "") return "legacy fields not cleared";
                    if (ev.GetString("tag") != "old user") return "legacy user tag " + ev.GetString("tag");
                    if (!LevelStorage.TryGetData(ev, out var d) || d.Uid != "legacy-u") return "legacy uid";
                    var root = V3Encode(level); var r = (Dictionary<string, object>)((List<Dictionary<string, object>>)root["decorations"])[0];
                    if ((r["tag"] as string) != "old user " + DecorationCarrier.Pack(d)) return "migrated encoded tag";
                    if (r.ContainsKey("maskingTarget") && (string)r["maskingTarget"] == "pev2:" + legacyBody) return "legacy carrier still encoded";
                    return null;
                });
            Check("V3-06 legacy real image/maskingTarget are never wiped",
                () => {
                    var m = V3Manifest(LevelEventType.AddDecoration); EnsureNativeCarrierInfo(LevelEventType.AddDecoration, m);
                    var ev = new LevelEvent(1, LevelEventType.AddDecoration);
                    ev["decorationImage"] = "art/my-logo.png"; ev["maskingTarget"] = "real-tag";
                    ev["tag"] = "pev3:" + DecorationCarrier.EncodeBase64Url(V3PayloadJson(m, "real-u", "\"velocity\":22"));
                    var level = CreateMinimalLevelData(); ((List<LevelEvent>)level.decorations).Add(ev);
                    if (LevelStorage.Restore(level).Restored != 1) return "restore";
                    if (ev.GetString("decorationImage") != "art/my-logo.png" || ev.GetString("maskingTarget") != "real-tag") return "real fields wiped";
                    return null;
                });
            Check("V3-07 user tag edit/reempty recomposes token only at encode",
                () => {
                    var level = V3NewCarrier(LevelEventType.AddDecoration, out _, out var row, "first", "edit-u");
                    LevelStorage.Restore(level); LevelStorage.TryGetData(row, out var data);
                    row["tag"] = "second third"; LevelStorage.SyncDecorations(level);
                    if (row.GetString("tag") != "second third") return "live tag edit leaked token";
                    string packed = DecorationCarrier.Pack(data);
                    var root = V3Encode(level); var r = (Dictionary<string, object>)((List<Dictionary<string, object>>)root["decorations"])[0];
                    if ((string)r["tag"] != "second third " + packed) return "edited tag not recomposed";
                    row["tag"] = ""; LevelStorage.SyncDecorations(level);
                    if (LevelStorage.TryCreateSnapshot(row, out var snap, out _) && snap.Tag != "") return "cleared tag not empty";
                    root = V3Encode(level); r = (Dictionary<string, object>)((List<Dictionary<string, object>>)root["decorations"])[0];
                    return (string)r["tag"] == packed ? null : "cleared tag dropped payload";
                });
            Check("V3-08 clone gets fresh UID and clean tag; legacy clipboard payload survives",
                () => {
                    var level = V3NewCarrier(LevelEventType.AddDecoration, out _, out var row, "clip", "orig-u");
                    LevelStorage.Restore(level);
                    var copy = row.Copy();
                    LevelStorage.PropagateCopy(row, copy);
                    LevelStorage.FinishEditorCopy(row, copy);
                    if (!LevelStorage.TryGetData(copy, out var cd) || cd.Uid == "orig-u") return "copy uid not fresh";
                    if (copy.GetString("tag") != "clip") return "copy tag dirty";
                    var token = DecorationCarrier.Pack(cd);
                    if (DecorationCarrier.StripTagPayload(copy.GetString("tag")) != "clip") return "copy strip";
                    if (token.IndexOf('=') >= 0) return "bad token";
                    return null;
                });
            Check("V3-09 declared legacy contentSha256 accepts old frozen package locks", () => {
                var m = V3Manifest(LevelEventType.AddDecoration);
                string oldHash = new string('A', 64);
                // A real native lock has the old (now different) assembly SHA; the legacy
                // content hash must bridge both the content and that SHA change.
                var entry = new ChartDependencies.Entry { PackageId = m.PackageId, Version = "1.9.0",
                    Sha256 = new string('B', 64) };
                entry.ExtraFields[ChartDependencies.Entry.ContentKey] = oldHash;
                if (entry.Matches(m)) return "unlisted legacy hash was accepted";
                m.LegacyContentSha256V1.Add(oldHash);
                if (!entry.Matches(m)) return "declared legacy hash was not accepted";
                return null;
            });
            Check("V3-10 v2.0 native locks without contentSha match declared legacy AssemblySha", () => {
                var m = V3Manifest(LevelEventType.AddDecoration);
                m.AssemblySha256 = new string('E', 64);
                string oldAssembly = new string('D', 64);
                var entry = new ChartDependencies.Entry { PackageId = m.PackageId, Version = m.Version,
                    Sha256 = oldAssembly };
                if (entry.Matches(m)) return "unlisted legacy AssemblySha was accepted";
                m.LegacyAssemblySha256V1.Add(oldAssembly);
                if (!entry.Matches(m)) return "declared legacy AssemblySha was not accepted";
                return null;
            });
            Check("V3-11 multiple trailing pev3 tokens are hidden and not resurrected on save", () => {
                var m = V3Manifest(LevelEventType.AddDecoration); EnsureNativeCarrierInfo(LevelEventType.AddDecoration, m);
                string tokenA = "pev3:" + DecorationCarrier.EncodeBase64Url(V3PayloadJson(m, "uid-a", ""));
                string tokenB = "pev3:" + DecorationCarrier.EncodeBase64Url(V3PayloadJson(m, "uid-b", ""));
                var ev = new LevelEvent(1, LevelEventType.AddDecoration);
                ev["tag"] = "note " + tokenA + " " + tokenB;
                var level = CreateMinimalLevelData(); ((List<LevelEvent>)level.decorations).Add(ev);
                var summary = LevelStorage.Restore(level);
                if (summary.Restored != 1) return "restore " + string.Join(";", summary.Problems);
                if (ev.GetString("tag") != "note") return "live tag leaked: " + ev.GetString("tag");
                if (!LevelStorage.TryGetData(ev, out var data) || data.Uid != "uid-b") return "wrong token selected";
                var root = V3Encode(level);
                var deco = (Dictionary<string, object>)((List<Dictionary<string, object>>)root["decorations"])[0];
                if ((deco["tag"] as string) != "note " + DecorationCarrier.Pack(data)) return "encoded tag leaked: " + deco["tag"];
                return null;
            });
            Check("V3-12 valid v3 row keeps a real decorationImage named pev/<eventId>", () => {
                var level = V3NewCarrier(LevelEventType.AddDecoration, out var m, out var row, "mine", "uid-img");
                string marker = DecorationCarrier.MarkerPrefix + m.Id;
                row["decorationImage"] = marker;
                var summary = LevelStorage.Restore(level);
                if (summary.Restored != 1) return "restore " + string.Join(";", summary.Problems);
                if (row.GetString("decorationImage") != marker) return "valid image cleared on restore";
                var root = V3Encode(level);
                var deco = (Dictionary<string, object>)((List<Dictionary<string, object>>)root["decorations"])[0];
                if ((deco["decorationImage"] as string) != marker) return "valid image cleared on encode";
                return null;
            });
            Check("V3-13 copied missing-provider placeholder writes its new UID", () => {
                var m = V3Manifest(LevelEventType.AddDecoration);
                string token = "pev3:" + DecorationCarrier.EncodeBase64Url(V3PayloadJson(m, "old-uid", ""));
                if (!DecorationCarrier.TrySplitTag(token, out _, out var data, out _)) return "parse";
                data.IsPlaceholder = true;
                var copy = data.Clone("new-uid");
                string tagged = DecorationCarrier.SerializedTag(new LevelEvent(1, LevelEventType.AddDecoration), copy);
                if (!DecorationCarrier.TrySplitTag(tagged, out _, out var reparsed, out _) || reparsed.Uid != "new-uid")
                    return "placeholder saved old uid: " + reparsed?.Uid;
                return null;
            });
        }
    }
}
