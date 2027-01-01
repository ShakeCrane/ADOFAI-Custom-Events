using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using ADOFAI;
using Newtonsoft.Json.Linq;
using PEV.Model;
using PEV.Registry;

namespace PEV.Storage
{
    /// <summary>
    /// Clean v2.0 chart package manifest stored under the root "pev" key in level.adofai.
    /// Preserves unknown future schemas/fields verbatim so unsupported versions never suffer silent data loss.
    /// </summary>
    internal static class ChartDependencies
    {
        internal const string RootKey = "pev";

        internal sealed class Entry
        {
            internal const string ContentKey = "contentSha256V1";
            internal string PackageId;
            internal string Version;
            internal string File;
            internal string Sha256;
            internal readonly Dictionary<string, JToken> ExtraFields = new Dictionary<string, JToken>(StringComparer.Ordinal);

            internal Entry Clone()
            {
                var copy = new Entry { PackageId = PackageId, Version = Version, File = File, Sha256 = Sha256 };
                foreach (var kv in ExtraFields) copy.ExtraFields.Add(kv.Key, kv.Value?.DeepClone());
                return copy;
            }

            internal static Entry For(EventManifest manifest, Entry previous = null)
            {
                var entry = previous?.Clone() ?? new Entry();
                entry.PackageId = manifest.PackageId;
                entry.Version = manifest.Version;
                entry.File = string.IsNullOrEmpty(manifest.SourcePath) ? (previous?.File ?? "") : Path.GetFileName(manifest.SourcePath);
                entry.Sha256 = manifest.AssemblySha256 ?? "";
                var content = Loading.EventLoader.SnapshotOf(manifest)?.ContentSha256V1;
                if (!string.IsNullOrEmpty(content)) entry.ExtraFields[ContentKey] = content;
                return entry;
            }

            internal string ContentHash => ExtraFields.TryGetValue(ContentKey, out var token) ? (string)token : null;

            internal bool Matches(EventManifest manifest)
            {
                if (manifest == null || manifest.PackageId != PackageId) return false;
                // A package that has been updated may explicitly carry old content fingerprints.
                // Such locks still select that provider, then the normal row migrator upgrades
                // the data version atomically (never silently reusing the new payload).
                // Native packs also change AssemblySha256 between releases, so the legacy
                // content fingerprint is checked before the old assembly hash.
                if (ContentHash != null && manifest.LegacyContentSha256V1.Any(hash =>
                    string.Equals(hash, ContentHash, StringComparison.OrdinalIgnoreCase))) return true;
                if (!(string.IsNullOrEmpty(Sha256) ||
                      string.Equals(Sha256, manifest.AssemblySha256, StringComparison.OrdinalIgnoreCase) ||
                      manifest.LegacyAssemblySha256V1.Any(hash =>
                          string.Equals(hash, Sha256, StringComparison.OrdinalIgnoreCase)))) return false;
                bool currentContent = ContentHash == null ||
                    string.Equals(ContentHash, Loading.EventLoader.SnapshotOf(manifest)?.ContentSha256V1,
                        StringComparison.OrdinalIgnoreCase);
                return currentContent && Version == manifest.Version;
            }

            // The same package can be used by a pinned placeholder and an editable row.
            // Keep both constraints regardless of which carrier is visited first.
            internal static Entry Merge(Entry first, Entry next)
            {
                if (first == null) return next;
                if (next == null) return first;
                bool Conflict(string a, string b) => !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
                    !string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
                if (first.PackageId != next.PackageId || first.Version != next.Version ||
                    Conflict(first.Sha256, next.Sha256) || Conflict(first.ContentHash, next.ContentHash))
                    throw new InvalidOperationException($"Conflicting sources for event package '{next.PackageId}'");
                if ((!string.IsNullOrEmpty(first.Sha256) || string.IsNullOrEmpty(next.Sha256)) &&
                    (first.ContentHash != null || next.ContentHash == null)) return first;
                var merged = first.Clone();
                if (string.IsNullOrEmpty(merged.Sha256)) merged.Sha256 = next.Sha256;
                if (next.ContentHash != null) merged.ExtraFields[ContentKey] = next.ContentHash;
                return merged;
            }
        }

        internal sealed class State
        {
            internal readonly List<Entry> Entries = new List<Entry>();
            internal string Error;
            internal string WriteBlockReason;
            internal JObject OpaqueRoot;
            internal JToken InvalidRoot;
            internal Entry Find(string packageId) => Entries.FirstOrDefault(e => e.PackageId == packageId);
            internal readonly Dictionary<string, JToken> ExtraRootFields = new Dictionary<string, JToken>(StringComparer.Ordinal);
        }

        private static readonly ConditionalWeakTable<LevelData, State> ByLevel =
            new ConditionalWeakTable<LevelData, State>();

        internal static State Get(LevelData level) =>
            level == null ? new State() : ByLevel.GetValue(level, _ => new State());

        internal static void Set(LevelData level, State state)
        {
            if (level == null) return;
            ByLevel.Remove(level);
            ByLevel.Add(level, state ?? new State());
        }

        internal static void Copy(LevelData source, LevelData copy)
        {
            if (source == null || copy == null) return;
            var s = Get(source);
            var clone = new State
            {
                Error = s.Error,
                WriteBlockReason = s.WriteBlockReason,
                OpaqueRoot = s.OpaqueRoot?.DeepClone() as JObject,
                InvalidRoot = s.InvalidRoot?.DeepClone()
            };
            foreach (var kv in s.ExtraRootFields)
                clone.ExtraRootFields[kv.Key] = kv.Value?.DeepClone();
            foreach (var e in s.Entries) clone.Entries.Add(e.Clone());
            Set(copy, clone);
        }

        internal static State Read(Dictionary<string, object> root)
        {
            var state = new State();
            if (root == null || !root.TryGetValue(RootKey, out var raw)) return state;
            JToken original = null;
            try
            {
                original = raw == null ? JValue.CreateNull() : raw as JToken ?? JToken.FromObject(raw);
                if (!(original is JObject token)) throw new FormatException("pev root must be an object");
                var schema = token["schema"];
                if ((schema?.Type != JTokenType.Integer && schema?.Type != JTokenType.Float) || schema.Value<double>() != 2)
                    throw new FormatException($"unsupported chart pev schema {schema}");

                foreach (var prop in token.Properties())
                    if (prop.Name != "schema" && prop.Name != "packages")
                        state.ExtraRootFields[prop.Name] = prop.Value.DeepClone();

                if (!token.TryGetValue("packages", out var packages)) return state;
                if (!(packages is JArray arr)) throw new FormatException("pev.packages must be an array");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var child in arr)
                {
                    if (!(child is JObject item)) throw new FormatException("invalid package entry");
                    string Field(string name, string fallback = "")
                    {
                        if (!item.TryGetValue(name, out var value)) return fallback;
                        if (value.Type != JTokenType.String) throw new FormatException($"invalid package field '{name}'");
                        return (string)value;
                    }
                    string pid = Field("packageId");
                    if (!EventManifest.IsValidPackageId(pid) || !seen.Add(pid))
                        throw new FormatException($"missing, invalid or duplicate package id '{pid}'");
                    var entry = new Entry
                    {
                        PackageId = pid,
                        Version = Field("version", "2.0.0"),
                        File = Field("file"),
                        Sha256 = Field("sha256")
                    };
                    bool Digest(string s) => s.Length == 64 && s.All(Uri.IsHexDigit);
                    if (string.IsNullOrWhiteSpace(entry.Version) || (entry.Sha256.Length != 0 && !Digest(entry.Sha256)) ||
                        (item.ContainsKey(Entry.ContentKey) && !Digest(Field(Entry.ContentKey))))
                        throw new FormatException($"invalid version or sha256 for '{pid}'");
                    foreach (var p in item.Properties())
                        if (p.Name != "packageId" && p.Name != "version" && p.Name != "file" && p.Name != "sha256")
                            entry.ExtraFields[p.Name] = p.Value.DeepClone();
                    state.Entries.Add(entry);
                }
            }
            catch (Exception e)
            {
                // Parsing is all-or-nothing: no code may consume a partially validated lock table.
                state = new State { Error = e.Message };
                if (original is JObject obj) state.OpaqueRoot = (JObject)obj.DeepClone();
                else state.InvalidRoot = original?.DeepClone();
            }
            return state;
        }

        internal static IEnumerable<EventInstanceData> UsedEvents(Dictionary<string, object> root)
        {
            if (root == null) yield break;
            if (root.TryGetValue("actions", out var rawActions) && rawActions is System.Collections.IEnumerable actions)
            {
                foreach (var obj in actions)
                {
                    if (!TryGetStringField(obj, "eventType", out string et) ||
                        !string.Equals(et, "EditorComment", StringComparison.Ordinal))
                        continue;
                    if (!TryGetStringField(obj, "comment", out string comment)) continue;
                    var parsed = EventInstanceData.ParseComment(comment, out _);
                    if (parsed != null && !parsed.IsPlaceholder && parsed.NonObjectPayload == null) yield return parsed;
                }
            }
            if (root.TryGetValue("decorations", out var rawDecos) && rawDecos is System.Collections.IEnumerable decos)
            {
                foreach (var obj in decos)
                {
                    if (!TryGetStringField(obj, "eventType", out var et) || !DecorationCarrier.IsCarrierTypeName(et)) continue;
                    TryGetStringField(obj, "tag", out string tag);
                    TryGetStringField(obj, "decorationImage", out string img);
                    TryGetStringField(obj, "maskingTarget", out string mt);
                    var parsed = DecorationCarrier.ReadFields(et, tag, img, mt, out _);
                    if (parsed != null && !parsed.IsPlaceholder && parsed.NonObjectPayload == null) yield return parsed;
                }
            }
        }

        private static bool TryGetStringField(object container, string key, out string value)
        {
            value = null;
            if (container is IDictionary<string, object> dict)
            {
                if (!dict.TryGetValue(key, out var raw) || raw == null) return false;
                value = raw is JValue j && j.Type == JTokenType.String ? (string)j : raw as string;
                return value != null;
            }
            if (container is JObject jobj)
            {
                if (!jobj.TryGetValue(key, StringComparison.Ordinal, out var tok) || tok == null || tok.Type == JTokenType.Null)
                    return false;
                value = tok.Type == JTokenType.String ? tok.Value<string>() : null;
                return value != null;
            }
            return false;
        }

        internal static void Write(LevelData level, Dictionary<string, object> root)
        {
            if (level == null || root == null) return;
            var prevState = Get(level);
            if (prevState.WriteBlockReason != null) throw new InvalidOperationException(prevState.WriteBlockReason);

            if (prevState.Error != null || prevState.OpaqueRoot != null || prevState.InvalidRoot != null)
            {
                var original = prevState.OpaqueRoot ?? prevState.InvalidRoot;
                if (original == null) throw new InvalidOperationException("Cannot preserve pev root: " + prevState.Error);
                root[RootKey] = ToPlainObject(original);
                return;
            }

            var usedPackages = new Dictionary<string, Entry>(StringComparer.Ordinal);
            bool keepAll = false;
            void Include(Entry entry)
            {
                if (entry == null) { keepAll = true; return; }
                usedPackages.TryGetValue(entry.PackageId, out var other);
                usedPackages[entry.PackageId] = Entry.Merge(other, entry);
            }

            void CollectFrom(IEnumerable<LevelEvent> events)
            {
                if (events == null) return;
                foreach (var ev in events)
                {
                    if (!LevelStorage.TryGetData(ev, out var data)) continue;
                    var previous = prevState.Find(data.PackageId);
                    if (data.IsPlaceholder)
                    {
                        Include(data.Source ?? previous);
                        continue;
                    }
                    if (!EventRegistry.TryGetById(data.Id, out var manifest) || manifest.IsPlaceholder ||
                        manifest.PackageId != data.PackageId || data.Source?.Matches(manifest) == false ||
                        previous?.Matches(manifest) == false)
                        throw new InvalidOperationException($"Unresolved event package for '{data.Id}'");
                    Include(Entry.For(manifest, previous ?? data.Source));
                }
            }

            CollectFrom(level.levelEvents);
            CollectFrom(level.decorations);
            if (keepAll)
                foreach (var previous in prevState.Entries) Include(previous);

            if (usedPackages.Count == 0 && prevState.ExtraRootFields.Count == 0)
            {
                root.Remove(RootKey);
                return;
            }

            var packagesList = new List<object>();
            foreach (var entry in usedPackages.Values.OrderBy(e => e.PackageId, StringComparer.Ordinal))
            {
                var d = new Dictionary<string, object>
                {
                    ["packageId"] = entry.PackageId,
                    ["version"] = entry.Version ?? "2.0.0",
                    ["file"] = entry.File ?? ""
                };
                if (!string.IsNullOrEmpty(entry.Sha256)) d["sha256"] = entry.Sha256;
                foreach (var kv in entry.ExtraFields)
                    if (!d.ContainsKey(kv.Key))
                        d[kv.Key] = ToPlainObject(kv.Value);
                packagesList.Add(d);
            }

            var rootDict = new Dictionary<string, object>
            {
                ["schema"] = 2,
                ["packages"] = packagesList
            };
            foreach (var kv in prevState.ExtraRootFields)
                if (!rootDict.ContainsKey(kv.Key))
                    rootDict[kv.Key] = ToPlainObject(kv.Value);

            root[RootKey] = rootDict;
        }

        private static object ToPlainObject(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token is JObject obj)
            {
                var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var prop in obj.Properties())
                    dict[prop.Name] = ToPlainObject(prop.Value);
                return dict;
            }
            if (token is JArray arr)
            {
                var list = new List<object>(arr.Count);
                foreach (var item in arr) list.Add(ToPlainObject(item));
                return list;
            }
            if (token is JValue v) return v.Value;
            return token.ToString();
        }
    }
}
