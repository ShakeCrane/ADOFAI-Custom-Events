using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using ADOFAI;
using Newtonsoft.Json.Linq;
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
            internal string PackageId;
            internal string Version;
            internal string File;
            internal string Sha256;
            internal readonly Dictionary<string, JToken> ExtraFields = new Dictionary<string, JToken>(StringComparer.Ordinal);
        }

        internal sealed class State
        {
            internal readonly List<Entry> Entries = new List<Entry>();
            internal string Error;
            internal JObject OpaqueRoot;
            internal readonly Dictionary<string, JToken> ExtraRootFields = new Dictionary<string, JToken>(StringComparer.Ordinal);
        }

        private static readonly ConditionalWeakTable<LevelData, State> ByLevel =
            new ConditionalWeakTable<LevelData, State>();

        internal static State Get(LevelData level) =>
            level != null && ByLevel.TryGetValue(level, out var state) ? state : new State();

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
                OpaqueRoot = s.OpaqueRoot?.DeepClone() as JObject
            };
            foreach (var kv in s.ExtraRootFields)
                clone.ExtraRootFields[kv.Key] = kv.Value?.DeepClone();
            foreach (var e in s.Entries)
            {
                var ce = new Entry { PackageId = e.PackageId, Version = e.Version, File = e.File, Sha256 = e.Sha256 };
                foreach (var kv in e.ExtraFields)
                    ce.ExtraFields[kv.Key] = kv.Value?.DeepClone();
                clone.Entries.Add(ce);
            }
            Set(copy, clone);
        }

        internal static State Read(Dictionary<string, object> root)
        {
            var state = new State();
            if (root == null || !root.TryGetValue(RootKey, out var raw) || raw == null) return state;
            try
            {
                var token = raw as JObject ?? JToken.FromObject(raw) as JObject;
                if (token == null) { state.Error = "pev root must be an object"; return state; }
                int schema = token.Value<int?>("schema") ?? 0;
                if (schema != 2)
                {
                    state.Error = $"unsupported chart pev schema {schema}";
                    state.OpaqueRoot = token.DeepClone() as JObject;
                    return state;
                }

                foreach (var prop in token.Properties())
                {
                    if (prop.Name == "schema" || prop.Name == "packages") continue;
                    state.ExtraRootFields[prop.Name] = prop.Value?.DeepClone();
                }

                if (token["packages"] is JArray arr)
                {
                    foreach (var item in arr.OfType<JObject>())
                    {
                        string pid = item.Value<string>("packageId");
                        if (string.IsNullOrWhiteSpace(pid)) continue;
                        var entry = new Entry
                        {
                            PackageId = pid.Trim(),
                            Version = item.Value<string>("version") ?? "2.0.0",
                            File = item.Value<string>("file") ?? "",
                            Sha256 = item.Value<string>("sha256") ?? ""
                        };
                        foreach (var p in item.Properties())
                        {
                            if (p.Name == "packageId" || p.Name == "version" || p.Name == "file" || p.Name == "sha256")
                                continue;
                            entry.ExtraFields[p.Name] = p.Value?.DeepClone();
                        }
                        state.Entries.Add(entry);
                    }
                }
            }
            catch (Exception e) { state.Error = e.Message; }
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
                    if (!EventInstanceData.IsPevComment(comment)) continue;
                    var parsed = EventInstanceData.ParseComment(comment, out _);
                    if (parsed != null && !string.IsNullOrEmpty(parsed.Id)) yield return parsed;
                }
            }
            if (root.TryGetValue("decorations", out var rawDecos) && rawDecos is System.Collections.IEnumerable decos)
            {
                foreach (var obj in decos)
                {
                    if (!TryGetStringField(obj, "decorationImage", out string img) || !DecorationCarrier.IsOurs(img))
                        continue;
                    if (!TryGetStringField(obj, "maskingTarget", out string mt)) continue;
                    if (DecorationCarrier.TryUnpack(mt, out var parsed) && !string.IsNullOrEmpty(parsed.Id))
                        yield return parsed;
                }
            }
        }

        private static bool TryGetStringField(object container, string key, out string value)
        {
            value = null;
            if (container is IDictionary<string, object> dict)
            {
                if (!dict.TryGetValue(key, out var raw) || raw == null) return false;
                value = raw is JToken jt ? jt.Value<string>() : raw.ToString();
                return true;
            }
            if (container is JObject jobj)
            {
                if (!jobj.TryGetValue(key, StringComparison.Ordinal, out var tok) || tok == null || tok.Type == JTokenType.Null)
                    return false;
                value = tok.Type == JTokenType.String ? tok.Value<string>() : tok.ToString();
                return true;
            }
            return false;
        }

        internal static void Write(LevelData level, Dictionary<string, object> root)
        {
            if (level == null || root == null) return;
            var prevState = Get(level);

            // Preserve unknown future schema roots losslessly instead of stripping or downgrading.
            if (prevState.OpaqueRoot != null)
            {
                root[RootKey] = ToPlainObject(prevState.OpaqueRoot);
                return;
            }

            var usedPackages = new Dictionary<string, Entry>(StringComparer.Ordinal);
            bool hasUnresolvedPlaceholder = false;

            void CollectFrom(IEnumerable<LevelEvent> events)
            {
                if (events == null) return;
                foreach (var ev in events)
                {
                    if (ev == null || !LevelStorage.TryGetData(ev, out var data)) continue;
                    if (data.IsPlaceholder || string.IsNullOrEmpty(data.Id))
                    {
                        if (!string.IsNullOrEmpty(data.PackageId))
                        {
                            var matchingPrev = prevState.Entries.FirstOrDefault(e =>
                                string.Equals(e.PackageId, data.PackageId, StringComparison.Ordinal));
                            if (matchingPrev != null && !usedPackages.ContainsKey(matchingPrev.PackageId))
                                usedPackages[matchingPrev.PackageId] = matchingPrev;
                            else
                                hasUnresolvedPlaceholder = true;
                        }
                        else
                        {
                            hasUnresolvedPlaceholder = true;
                        }
                        continue;
                    }

                    if (EventRegistry.TryGetById(data.Id, out var manifest) && !manifest.IsPlaceholder &&
                        (string.IsNullOrEmpty(data.PackageId) || string.Equals(data.PackageId, manifest.PackageId, StringComparison.Ordinal)))
                    {
                        if (!usedPackages.ContainsKey(manifest.PackageId))
                        {
                            var next = new Entry
                            {
                                PackageId = manifest.PackageId,
                                Version = manifest.Version,
                                File = string.IsNullOrEmpty(manifest.SourcePath) ? "" : Path.GetFileName(manifest.SourcePath),
                                Sha256 = manifest.AssemblySha256 ?? ""
                            };
                            var prevEntry = prevState.Entries.FirstOrDefault(e =>
                                string.Equals(e.PackageId, manifest.PackageId, StringComparison.Ordinal));
                            if (prevEntry != null)
                            {
                                foreach (var kv in prevEntry.ExtraFields)
                                    next.ExtraFields[kv.Key] = kv.Value?.DeepClone();
                            }
                            usedPackages[manifest.PackageId] = next;
                        }
                    }
                    else
                    {
                        hasUnresolvedPlaceholder = true;
                    }
                }
            }

            CollectFrom(level.levelEvents);
            CollectFrom(level.decorations);

            if (hasUnresolvedPlaceholder)
            {
                foreach (var prev in prevState.Entries)
                    if (!usedPackages.ContainsKey(prev.PackageId))
                        usedPackages[prev.PackageId] = prev;
            }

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
