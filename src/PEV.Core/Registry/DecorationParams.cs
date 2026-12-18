using System;
using System.Collections.Generic;
using System.Linq;
using ADOFAI;
using HarmonyLib;
using PEV.Model;
using PEV.Storage;
using PropertyInfo = ADOFAI.PropertyInfo;

namespace PEV.Registry
{
    /// <summary>
    /// Injects decoration-backed custom parameters into ADOFAI's AddDecoration metadata with:
    /// - Strictly namespaced panel keys (preventing carrier/native field collision & recursive payload inflation)
    /// - Explicit safe native passthrough whitelist (scale, rotation, color, opacity, depth, parallax, tag, etc.)
    /// - Harmony CheckIfShown enforcement with strict AND semantics (ownership marker AND ShowIf AND !HideIf)
    ///   fixing ADOFAI's built-in OR semantics across showIf pairs.
    /// </summary>
    public static class DecorationParams
    {
        public static readonly LevelEventType NativeType = LevelEventType.AddDecoration;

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
        }

        private static readonly List<string> Injected = new List<string>();
        private static readonly Dictionary<(string, string), string> PanelKeys = new Dictionary<(string, string), string>();
        private static readonly Dictionary<string, ParamRule> RulesByPanelKey = new Dictionary<string, ParamRule>(StringComparer.Ordinal);
        private static Dictionary<string, PropertyInfo> _published;

        public static IEnumerable<string> InjectedNames => Injected;
        public static bool IsInjected(string name) => name != null && RulesByPanelKey.ContainsKey(name);
        public static bool IsConditional(string name) => name != null && RulesByPanelKey.TryGetValue(name, out var rule) &&
            (rule.Spec.ShowIf?.Count > 0 || rule.Spec.HideIf?.Count > 0);

        internal static string PanelKey(EventManifest manifest, string paramName)
        {
            if (manifest == null || string.IsNullOrEmpty(paramName)) return paramName;
            if (PanelKeys.TryGetValue((manifest.Id, paramName), out var mapped)) return mapped;
            if (NativePassthroughWhitelist.Contains(paramName)) return paramName;
            return GeneratedKey(manifest, paramName);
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
            RulesByPanelKey.TryGetValue(key, out var rule) && ReferenceEquals(rule.Property, property);

        internal static void ClearChart()
        {
            if (_published != null)
                foreach (var name in Injected)
                    if (_published.TryGetValue(name, out var current) && Owns(name, current)) _published.Remove(name);
            _published = null;
            Injected.Clear();
            PanelKeys.Clear();
            RulesByPanelKey.Clear();
        }

        public static bool TryGetNativeInfo(out LevelEventInfo info)
        {
            info = null;
            if (GCS.levelEventsInfo == null) return false;

            try
            {
                if (GCS.levelEventTypeString != null
                    && GCS.levelEventTypeString.TryGetValue(NativeType, out var key)
                    && !string.IsNullOrEmpty(key)
                    && GCS.levelEventsInfo.TryGetValue(key, out info)
                    && info != null)
                    return true;
            }
            catch { }

            return GCS.levelEventsInfo.TryGetValue(NativeType.ToString(), out info) && info != null;
        }

        public static void Publish(Action<string> log = null)
        {
            if (!TryGetNativeInfo(out var info))
            {
                log?.Invoke("AddDecoration metadata missing; decoration params not published");
                return;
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

            if (!ReferenceEquals(_published, info.propertiesInfo)) ClearChart();
            var staged = new List<(string Key, ParamRule Rule)>();
            var names = new Dictionary<(string, string), string>();
            foreach (var m in EventRegistry.InPackageOrder(EventRegistry.All.Where(x => x.DecorationBacked)))
            {
                foreach (var spec in m.OrderedParams)
                {
                    var lookup = (m.Id, spec.Name);
                    if (PanelKeys.TryGetValue(lookup, out var existing))
                    {
                        if (existing != spec.Name && (!info.propertiesInfo.TryGetValue(existing, out var current) || !Owns(existing, current)))
                            throw new InvalidOperationException($"decoration property '{existing}' has been replaced");
                        continue;
                    }
                    if (NativePassthroughWhitelist.Contains(spec.Name) && info.propertiesInfo.ContainsKey(spec.Name))
                    {
                        names.Add(lookup, spec.Name);
                        continue;
                    }
                    string key = GeneratedKey(m, spec.Name);
                    for (int n = 1; info.propertiesInfo.ContainsKey(key); ++n)
                        key = $"__pev_{(int)EventRegistry.GetVirtualType(m.Id)}~{n}_{spec.Name}";
                    names.Add(lookup, key);
                    var dict = spec.ToPropertyDict();
                    dict["name"] = key;
                    dict["showIf"] = new List<object> { "decorationImage", DecorationCarrier.MarkerFor(m) };
                    dict.Remove("hideIf");
                    dict["encode"] = false;
                    dict["canBeDisabled"] = false;
                    if (homeGroup != null && !info.groups.Any(g => g.name == spec.Group)) dict["group"] = homeGroup;
                    staged.Add((key, new ParamRule { Manifest = m, Spec = spec, Property = new PropertyInfo(dict, info) }));
                }
            }
            _published = info.propertiesInfo;
            foreach (var pair in names) PanelKeys.Add(pair.Key, pair.Value);
            foreach (var item in staged)
            {
                _published.Add(item.Key, item.Rule.Property);
                Injected.Add(item.Key);
                RulesByPanelKey.Add(item.Key, item.Rule);
            }
            if (staged.Count != 0) log?.Invoke($"decoration params: {staged.Count} added to {NativeType}");
        }

        internal static bool EvaluateRule(string panelKey, LevelEvent ev)
        {
            if (!RulesByPanelKey.TryGetValue(panelKey, out var rule)) return true;
            if (ev == null) return false;
            if (ev.isFake) return ev.realEvents != null && ev.realEvents.Count != 0 &&
                ev.realEvents.All(real => real != null && !real.isFake && EvaluateRule(panelKey, real));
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
            return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        }

        [HarmonyPatch(typeof(PropertyInfo), nameof(PropertyInfo.CheckIfShown))]
        private static class CheckIfShownPatch
        {
            private static void Postfix(PropertyInfo __instance, LevelEvent __0, ref bool __result)
            {
                if (__instance == null || string.IsNullOrEmpty(__instance.name)) return;
                if (!__result || !Owns(__instance.name, __instance)) return;
                __result = EvaluateRule(__instance.name, __0);
            }
        }
    }
}
