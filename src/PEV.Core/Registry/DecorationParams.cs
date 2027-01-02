using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ADOFAI;
using HarmonyLib;
using PEV.Model;
using PEV.Storage;
using PropertyInfo = ADOFAI.PropertyInfo;

namespace PEV.Registry
{
    /// <summary>
    /// Injects decoration-backed custom parameters into the native ADOFAI metadata family the
    /// manifest declares (AddDecoration, AddParticle, AddText or AddObject) with:
    /// - Strictly namespaced panel keys (preventing carrier/native field collision & recursive payload inflation)
    /// - Explicit safe native passthrough whitelist, only reused when the selected family really has that field
    ///   (scale, rotation, color, opacity, depth, parallax, tag, etc.)
    /// - Harmony CheckIfShown enforcement with strict AND semantics (ownership marker AND ShowIf AND !HideIf)
    ///   fixing ADOFAI's built-in OR semantics across showIf pairs.
    /// </summary>
    public static class DecorationParams
    {
        public static readonly LevelEventType NativeType = LevelEventType.AddDecoration;

        // Stable publishing order. AddDecoration is first so the legacy single-family path keeps
        // exactly the same order of operations as before the other three families were supported.
        private static readonly LevelEventType[] NativeFamilies =
        {
            LevelEventType.AddDecoration,
            LevelEventType.AddParticle,
            LevelEventType.AddText,
            LevelEventType.AddObject
        };

        /// <summary>Safe native AddDecoration properties that custom decorations may deliberately reuse.</summary>
        private static readonly HashSet<string> NativePassthroughWhitelist = new HashSet<string>(StringComparer.Ordinal)
        {
            "position", "relativeTo", "pivotOffset", "rotation", "lockRotation", "scale", "lockScale",
            "tile", "color", "opacity", "depth", "parallax", "parallaxOffset", "tag",
            "hitbox", "hitboxEventTag", "failHitboxType", "failHitboxScale", "failHitboxOffset", "failHitboxRotation"
        };

        private sealed class ParamRule
        {
            internal EventManifest Manifest;
            internal ParamSpec Spec;
            internal PropertyInfo Property;
            internal LevelEventInfo Info;
            internal Dictionary<string, PropertyInfo> Table;
            internal LevelEventType Family;
            internal string Key;
        }

        private static readonly List<ParamRule> Injected = new List<ParamRule>();
        private static readonly Dictionary<(string, string), string> PanelKeys = new Dictionary<(string, string), string>();
        private static readonly Dictionary<PropertyInfo, ParamRule> RulesByProperty = new Dictionary<PropertyInfo, ParamRule>();
        // The metadata dictionary each family published into. The editor caches controls built
        // from these PropertyInfo instances; a replaced table must invalidate and rebuild both.
        private static readonly Dictionary<LevelEventType, Dictionary<string, PropertyInfo>> PublishedTables =
            new Dictionary<LevelEventType, Dictionary<string, PropertyInfo>>();

        // Kept as the legacy AddDecoration view; internal code enumerates all families explicitly.
        public static IEnumerable<string> InjectedNames => InjectedNamesFor(NativeType);
        public static bool IsInjected(string name) => name != null && Injected.Any(rule => rule.Key == name);
        public static bool IsConditional(string name) => name != null && Injected.Any(rule => rule.Key == name &&
            (rule.Spec.ShowIf?.Count > 0 || rule.Spec.HideIf?.Count > 0));

        internal static IEnumerable<LevelEventType> InjectedFamilies =>
            Injected.Select(rule => rule.Family).Distinct().ToArray();

        internal static IEnumerable<string> InjectedNamesFor(LevelEventType family) =>
            Injected.Where(rule => rule.Family == family).Select(rule => rule.Key).ToArray();

        internal static string PanelKey(EventManifest manifest, string paramName)
        {
            if (manifest == null || string.IsNullOrEmpty(paramName)) return paramName;
            if (PanelKeys.TryGetValue((manifest.Id, paramName), out var mapped)) return mapped;
            if (IsNativePassthrough(manifest, paramName)) return paramName;
            return GeneratedKey(manifest, paramName);
        }

        private static bool IsNativePassthrough(EventManifest manifest, string name)
        {
            if (!NativePassthroughWhitelist.Contains(name)) return false;
            var spec = manifest.Params.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));
            if (!TryGetInfo(manifest.NativeDecorationType, out var info) || info.propertiesInfo == null)
            {
                // Legacy AddDecoration pre-publication queries keep bare whitelist names;
                // Publish revalidates the type against real metadata before reusing anything.
                return manifest.NativeDecorationType == LevelEventType.AddDecoration;
            }
            if (!info.propertiesInfo.TryGetValue(name, out var native)) return false;
            // A showIf/hideIf reference to an undeclared native field is a read-only lookup.
            return spec == null || ParamCoercion.IsNativeTypeCompatible(spec, native);
        }

        /// <summary>
        /// A decoration manifest may reference an undeclared native carrier field in
        /// showIf/hideIf (for example a read-only native property). Those names are allowed
        /// by the manifest model; unknown custom names are rejected there.
        /// </summary>
        private static readonly HashSet<string> DecorationNativeFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "position", "relativeTo", "pivotOffset", "rotation", "lockRotation", "scale", "lockScale",
            "tile", "color", "opacity", "depth", "parallax", "parallaxOffset", "tag",
            "hitbox", "hitboxEventTag", "failHitboxType", "failHitboxScale", "failHitboxOffset", "failHitboxRotation"
        };
        private static readonly HashSet<string> TextNativeFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "position", "relativeTo", "pivotOffset", "rotation", "lockRotation", "scale", "lockScale",
            "color", "opacity", "depth", "parallax", "parallaxOffset", "tag"
        };
        private static readonly HashSet<string> ParticleNativeFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "position", "relativeTo", "pivotOffset", "rotation", "lockRotation", "scale", "lockScale",
            "color", "depth", "parallax", "parallaxOffset", "tag"
        };
        private static readonly HashSet<string> ObjectNativeFields = new HashSet<string>(StringComparer.Ordinal)
        {
            "position", "relativeTo", "pivotOffset", "rotation", "lockRotation", "scale", "lockScale",
            "depth", "parallax", "parallaxOffset", "tag"
        };

        internal static bool IsNativeConditionReference(EventManifest manifest, string name)
        {
            if (manifest == null || string.IsNullOrEmpty(name) || !NativePassthroughWhitelist.Contains(name)) return false;
            HashSet<string> fields;
            switch (manifest.NativeDecorationType)
            {
                case LevelEventType.AddDecoration: fields = DecorationNativeFields; break;
                case LevelEventType.AddText: fields = TextNativeFields; break;
                case LevelEventType.AddParticle: fields = ParticleNativeFields; break;
                case LevelEventType.AddObject: fields = ObjectNativeFields; break;
                default: return false;
            }
            return fields.Contains(name);
        }

        /// <summary>
        /// ValueMatch converts these undeclared native carrier fields with
        /// Convert.ToInt32/ToSingle before comparing; a malformed comparison text would
        /// throw from the real PropertyInfo.CheckIfShown evaluator.
        /// </summary>
        internal static string NativeConditionValueType(string name)
        {
            switch (name)
            {
                case "rotation":
                case "opacity":
                case "failHitboxRotation":
                    return "Float";
                case "depth":
                    return "Int";
                default:
                    return null;
            }
        }

        private static string GeneratedKey(EventManifest manifest, string name)
        {
            var type = EventRegistry.GetVirtualType(manifest.Id);
            if (EventRegistry.TryGetByType(type, out var owner) && owner.Id == manifest.Id)
                return $"__pev_{(int)type}_{name}";
            // Pre-registration queries must not alias even when two IDs have the same FNV hash.
            return $"__pev_id{manifest.Id.Length}_{manifest.Id}_{name}";
        }

        internal static bool Owns(string key, PropertyInfo property) =>
            property != null && RulesByProperty.TryGetValue(property, out var rule) &&
            string.Equals(rule.Key, key, StringComparison.Ordinal);

        internal static void ClearChart()
        {
            foreach (var rule in Injected)
            {
                if (rule.Table != null && rule.Table.TryGetValue(rule.Key, out var current) &&
                    ReferenceEquals(current, rule.Property))
                    rule.Table.Remove(rule.Key);
            }
            Injected.Clear();
            PanelKeys.Clear();
            RulesByProperty.Clear();
            PublishedTables.Clear();
        }

        public static bool TryGetNativeInfo(out LevelEventInfo info)
        {
            return TryGetInfo(NativeType, out info);
        }

        internal static bool TryGetInfo(LevelEventType family, out LevelEventInfo info)
        {
            info = null;
            if (GCS.levelEventsInfo == null) return false;

            try
            {
                if (GCS.levelEventTypeString != null
                    && GCS.levelEventTypeString.TryGetValue(family, out var key)
                    && !string.IsNullOrEmpty(key)
                    && GCS.levelEventsInfo.TryGetValue(key, out info)
                    && info != null)
                    return true;
            }
            catch { }

            return GCS.levelEventsInfo.TryGetValue(family.ToString(), out info) && info != null;
        }

        public static void Publish(Action<string> log = null) => Publish(log, null);

        /// <summary>
        /// Headless tests cannot call ADOFAI's PropertyInfo constructor: it uses a netstandard
        /// extension type (CollectionExtensions) that the net48 test host does not provide.
        /// Production always takes the default path with the real constructor.
        /// </summary>
        internal static void Publish(Action<string> log,
            Func<Dictionary<string, object>, LevelEventInfo, PropertyInfo> propertyFactory)
        {
            // A replaced or missing native metadata table invalidates every control already
            // published: both its PropertyInfo and the inspector's cached Property are bound to
            // the old LevelEventInfo. Clear all families and rebuild the tables from scratch.
            if (PublishedTables.Count != 0)
            {
                foreach (var entry in PublishedTables.ToArray())
                {
                    if (!TryGetInfo(entry.Key, out var current) || !ReferenceEquals(entry.Value, current.propertiesInfo))
                    {
                        ClearChart();
                        break;
                    }
                }
            }

            var manifestsByFamily = new Dictionary<LevelEventType, List<EventManifest>>();
            foreach (var manifest in EventRegistry.InPackageOrder(EventRegistry.All.Where(x => x.DecorationBacked)))
            {
                if (!DecorationCarrier.IsCarrierType(manifest.NativeDecorationType)) continue;
                if (!manifestsByFamily.TryGetValue(manifest.NativeDecorationType, out var list))
                {
                    list = new List<EventManifest>();
                    manifestsByFamily.Add(manifest.NativeDecorationType, list);
                }
                list.Add(manifest);
            }
            if (manifestsByFamily.Count == 0) return;

            foreach (var family in NativeFamilies)
            {
                if (!manifestsByFamily.TryGetValue(family, out var manifests)) continue;
                if (!TryGetInfo(family, out var info) || info.propertiesInfo == null)
                {
                    log?.Invoke($"{family} metadata missing; decoration params not published");
                    continue;
                }

                string homeGroup = null;
                if (info.useGroups && info.groups != null && info.groups.Count > 0)
                {
                    foreach (var g in info.groups)
                    {
                        if (!string.IsNullOrEmpty(g.name) && homeGroup == null) homeGroup = g.name;
                        if (g.isDefault && !string.IsNullOrEmpty(g.name)) { homeGroup = g.name; break; }
                    }
                }

                var staged = new List<ParamRule>();
                var names = new List<KeyValuePair<(string Id, string Name), string>>();
                var pendingKeys = new HashSet<string>(StringComparer.Ordinal);
                foreach (var m in manifests)
                {
                    // Resolve all keys for this manifest first. ShowIf members are manifest
                    // parameter names; ADOFAI's native evaluator indexes propertiesInfo by panel
                    // key, so they must be translated to the same (possibly family-scoped or
                    // collision-renamed) keys that the controls are published under.
                    var manifestKeys = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var spec in m.OrderedParams)
                    {
                        var lookup = (m.Id, spec.Name);
                        if (PanelKeys.TryGetValue(lookup, out var existing))
                        {
                            // A pre-publication bare mapping was only provisional for legacy
                            // AddDecoration. Once real metadata exists, drop it if the type is
                            // incompatible so the value is published under a scoped key instead.
                            if (existing == spec.Name && NativePassthroughWhitelist.Contains(spec.Name) &&
                                info.propertiesInfo.TryGetValue(spec.Name, out var cachedNative) &&
                                !ParamCoercion.IsNativeTypeCompatible(spec, cachedNative))
                            {
                                PanelKeys.Remove(lookup);
                            }
                            else
                            {
                            if (existing != spec.Name && (!info.propertiesInfo.TryGetValue(existing, out var current) || !Owns(existing, current)))
                                throw new InvalidOperationException($"decoration property '{existing}' has been replaced");
                            manifestKeys[spec.Name] = existing;
                            continue;
                            }
                        }
                        if (NativePassthroughWhitelist.Contains(spec.Name) &&
                            info.propertiesInfo.TryGetValue(spec.Name, out var native) &&
                            ParamCoercion.IsNativeTypeCompatible(spec, native))
                        {
                            manifestKeys[spec.Name] = spec.Name;
                            names.Add(new KeyValuePair<(string, string), string>(lookup, spec.Name));
                            continue;
                        }
                        string key = GeneratedKey(m, spec.Name);
                        for (int n = 1; info.propertiesInfo.ContainsKey(key) || pendingKeys.Contains(key); ++n)
                            key = $"__pev_{(int)EventRegistry.GetVirtualType(m.Id)}~{n}_{spec.Name}";
                        pendingKeys.Add(key);
                        manifestKeys[spec.Name] = key;
                        names.Add(new KeyValuePair<(string, string), string>(lookup, key));
                    }

                    foreach (var spec in m.OrderedParams)
                    {
                        if (PanelKeys.ContainsKey((m.Id, spec.Name))) continue;
                        string key = manifestKeys[spec.Name];
                        if (string.Equals(key, spec.Name, StringComparison.Ordinal) &&
                            NativePassthroughWhitelist.Contains(spec.Name)) continue;

                        var dict = spec.ToPropertyDict();
                        dict["name"] = key;
                        if (spec.ShowIf != null && spec.ShowIf.Count > 0)
                        {
                            var show = new List<object>(spec.ShowIf.Count);
                            for (int i = 0; i + 1 < spec.ShowIf.Count; i += 2)
                            {
                                show.Add(manifestKeys.TryGetValue(spec.ShowIf[i], out var referenced)
                                    ? referenced : PanelKey(m, spec.ShowIf[i]));
                                show.Add(spec.ShowIf[i + 1]);
                            }
                            dict["showIf"] = show;
                        }
                        dict.Remove("hideIf");
                        dict["encode"] = false;
                        dict["canBeDisabled"] = false;
                        if (homeGroup != null && !info.groups.Any(g => g.name == spec.Group)) dict["group"] = homeGroup;
                        staged.Add(new ParamRule
                        {
                            Manifest = m, Spec = spec,
                            Property = propertyFactory != null ? propertyFactory(dict, info) : new PropertyInfo(dict, info),
                            Info = info, Table = info.propertiesInfo, Family = family, Key = key
                        });
                    }
                }

                foreach (var pair in names) PanelKeys.Add(pair.Key, pair.Value);
                foreach (var rule in staged)
                {
                    info.propertiesInfo.Add(rule.Key, rule.Property);
                    Injected.Add(rule);
                    RulesByProperty.Add(rule.Property, rule);
                }
                PublishedTables[family] = info.propertiesInfo;
                if (staged.Count != 0) log?.Invoke($"decoration params: {staged.Count} added to {family}");
            }
        }

        internal static bool EvaluateRule(string panelKey, LevelEvent ev)
        {
            if (panelKey == null) return true;
            ParamRule rule = null;
            foreach (var candidate in Injected)
                if (string.Equals(candidate.Key, panelKey, StringComparison.Ordinal)) { rule = candidate; break; }
            if (rule == null) return true;
            return EvaluateRule(rule, ev);
        }

        private static bool EvaluateRule(ParamRule rule, LevelEvent ev)
        {
            if (ev == null) return false;
            if (ev.isFake) return ev.realEvents != null && ev.realEvents.Count != 0 &&
                ev.realEvents.All(real => real != null && !real.isFake && EvaluateRule(rule, real));
            return LevelStorage.TryGetData(ev, out var data) && !data.IsPlaceholder && data.Id == rule.Manifest.Id &&
                data.PackageId == rule.Manifest.PackageId && Visible(ev, rule.Manifest, rule.Spec);
        }

        internal static bool Visible(LevelEvent ev, EventManifest manifest, ParamSpec spec)
        {
            if (spec.Hidden) return false;
            for (int i = 0; i < (spec.ShowIf?.Count ?? 0); i += 2)
                if (!MatchesParam(ev, manifest, spec.ShowIf[i], spec.ShowIf[i + 1])) return false;
            for (int i = 0; i < (spec.HideIf?.Count ?? 0); i += 2)
                if (MatchesParam(ev, manifest, spec.HideIf[i], spec.HideIf[i + 1])) return false;
            return true;
        }

        private static bool MatchesParam(LevelEvent ev, EventManifest manifest, string paramName, string expected)
        {
            string key = PanelKey(manifest, paramName);
            var data = ev.GetData();
            if (data == null || !data.TryGetValue(key, out var raw) || raw == null)
                return false;
            string actual = raw.ToString();
            var targetSpec = manifest?.Params?.FirstOrDefault(p => string.Equals(p.Name, paramName, StringComparison.Ordinal));
            string targetType = targetSpec?.Type;
            if (targetType == null)
            {
                switch (paramName)
                {
                    case "rotation":
                    case "opacity":
                    case "failHitboxRotation": targetType = "Float"; break;
                    case "depth": targetType = "Int"; break;
                }
            }
            // Compare numeric control values by value, never by locale/formatted text:
            // raw floats stringify as "0,5" on decimal-comma systems and "1.0"/"1e0"/"+5"
            // are all valid spellings of the same numeric comparison value.
            if (targetType == "Int" || targetType == "Rating")
            {
                if (int.TryParse(expected, NumberStyles.Integer, CultureInfo.InvariantCulture, out int expectedInt))
                {
                    try { return Convert.ToInt64(raw, CultureInfo.InvariantCulture) == expectedInt; }
                    catch { return false; }
                }
            }
            else if (targetType == "Float")
            {
                if (float.TryParse(expected, NumberStyles.Float, CultureInfo.InvariantCulture, out float expectedFloat) &&
                    !float.IsNaN(expectedFloat) && !float.IsInfinity(expectedFloat))
                {
                    try
                    {
                        double actualNumber = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                        if (double.IsNaN(actualNumber) || double.IsInfinity(actualNumber)) return false;
                        float actualFloat = (float)actualNumber;
                        float tolerance = Math.Max(1e-6f * Math.Max(Math.Abs(actualFloat), Math.Abs(expectedFloat)), float.Epsilon);
                        return Math.Abs(actualFloat - expectedFloat) < tolerance;
                    }
                    catch { return false; }
                }
            }
            bool isBoolSpec = targetSpec != null && targetSpec.Type == "Bool";
            bool looksBoolean = raw is bool || isBoolSpec ||
                (targetSpec == null &&
                 (string.Equals(actual, "True", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(actual, "False", StringComparison.OrdinalIgnoreCase)) &&
                 (expected == "true" || expected == "false" || expected == "Enabled"));
            if (looksBoolean)
            {
                bool actualBool;
                if (raw is bool b) actualBool = b;
                else if (bool.TryParse(actual, out bool parsed)) actualBool = parsed;
                else actualBool = string.Equals(actual, "Enabled", StringComparison.OrdinalIgnoreCase);
                // Host ValueMatch treats only exact "true" and "Enabled" as true; PEV's
                // strict AND evaluator normalizes JSON booleans to lowercase "true"/"false".
                bool expectedBool = expected == "true" || expected == "Enabled";
                return actualBool == expectedBool;
            }
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        }

        [HarmonyPatch(typeof(PropertyInfo), nameof(PropertyInfo.CheckIfShown))]
        private static class CheckIfShownPatch
        {
            private static void Postfix(PropertyInfo __instance, LevelEvent __0, string __1, ref bool __result)
            {
                if (__instance == null) return;
                if (!RulesByProperty.TryGetValue(__instance, out var rule)) return;
                // Preserve the host's invisible/group-tab gates; only the value-match
                // portion is replaced by PEV's typed AND evaluator.
                if (rule.Property.invisible || rule.Spec.Hidden ||
                    (rule.Info.useGroups && !string.Equals(rule.Property.groupName, __1, StringComparison.Ordinal)))
                {
                    __result = false;
                    return;
                }
                // Owned injected rules use PEV's typed AND evaluator even when the host's
                // ValueMatch returned false for a type it does not handle (Color, LongString,
                // MinMaxGradient, ...). Missing/invalid references are rejected at parse time.
                __result = EvaluateRule(rule, __0);
            }
        }
    }
}
