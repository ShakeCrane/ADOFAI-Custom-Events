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
            internal string Marker;
            internal EventManifest Manifest;
            internal List<(string ParamName, string ExpectedValue)> ShowIf = new List<(string, string)>();
            internal List<(string ParamName, string ExpectedValue)> HideIf = new List<(string, string)>();
        }

        private static readonly HashSet<string> Injected = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> PanelKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, ParamRule> RulesByPanelKey = new Dictionary<string, ParamRule>(StringComparer.Ordinal);
        private static readonly HashSet<string> Conditional = new HashSet<string>(StringComparer.Ordinal);

        public static IEnumerable<string> InjectedNames => Injected;
        public static bool IsInjected(string name) => name != null && Injected.Contains(name);
        public static bool IsConditional(string name) => name != null && Conditional.Contains(name);

        internal static string PanelKey(EventManifest manifest, string paramName)
        {
            if (manifest == null || string.IsNullOrEmpty(paramName)) return paramName;
            if (PanelKeys.TryGetValue(manifest.Id + "\0" + paramName, out var mapped)) return mapped;
            if (NativePassthroughWhitelist.Contains(paramName)) return paramName;
            return $"__pev_{PEV.Util.StableId.FromEventId(manifest.Id)}_{paramName}";
        }

        internal static void ClearChart()
        {
            if (TryGetNativeInfo(out var info))
                foreach (var name in Injected) info.propertiesInfo.Remove(name);
            Injected.Clear();
            Conditional.Clear();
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

            int added = 0, backed = 0;

            // Pass 1: Pre-assign deterministic PanelKeys for every decoration manifest before resolving conditions
            // so forward-referenced showIf/hideIf keys always resolve accurately.
            foreach (var m in EventRegistry.All)
            {
                if (!m.DecorationBacked) continue;
                backed++;
                foreach (var spec in m.Params)
                {
                    if (string.IsNullOrEmpty(spec.Name) || EventManifest.IsReservedDecorationParam(spec.Name)) continue;
                    string lookupKey = m.Id + "\0" + spec.Name;
                    if (NativePassthroughWhitelist.Contains(spec.Name) && info.propertiesInfo.ContainsKey(spec.Name))
                    {
                        PanelKeys[lookupKey] = spec.Name;
                    }
                    else
                    {
                        PanelKeys[lookupKey] = $"__pev_{PEV.Util.StableId.FromEventId(m.Id)}_{spec.Name}";
                    }
                }
            }

            // Pass 2: Publish PropertyInfo entries and strict AND ownership/condition rules.
            foreach (var m in EventRegistry.All)
            {
                if (!m.DecorationBacked) continue;
                string marker = DecorationCarrier.MarkerFor(m);

                foreach (var spec in m.Params)
                {
                    if (string.IsNullOrEmpty(spec.Name) || EventManifest.IsReservedDecorationParam(spec.Name)) continue;
                    try { ChoiceEnumFactory.Prepare(m, spec); }
                    catch (Exception e) { log?.Invoke($"choice '{spec.Name}' failed: {e.Message}"); continue; }

                    try { EnumLabels.Register(spec, log); }
                    catch (Exception e) { log?.Invoke($"enum labels for '{spec.Name}' failed: {e.Message}"); }

                    string panelKey = PanelKey(m, spec.Name);
                    if (NativePassthroughWhitelist.Contains(spec.Name) && string.Equals(panelKey, spec.Name, StringComparison.Ordinal))
                        continue;
                    if (info.propertiesInfo.ContainsKey(panelKey))
                        continue;

                    try
                    {
                        var dict = spec.ToPropertyDict();
                        dict["name"] = panelKey;
                        // Keep ONLY the ownership marker in ADOFAI's built-in showIf so ADOFAI's OR-evaluator
                        // never leaks this property onto unrelated decorations even without Harmony.
                        // Full AND semantics for ShowIf/HideIf are enforced by CheckIfShownPatch below.
                        dict["showIf"] = new List<object> { "decorationImage", marker };
                        dict.Remove("hideIf");
                        dict["encode"] = false;
                        dict["canBeDisabled"] = false;
                        if (!string.IsNullOrEmpty(homeGroup)) dict["group"] = homeGroup;

                        var rule = new ParamRule { Marker = marker, Manifest = m };
                        if (spec.ShowIf != null && spec.ShowIf.Count >= 2)
                        {
                            for (int i = 0; i + 1 < spec.ShowIf.Count; i += 2)
                                rule.ShowIf.Add((spec.ShowIf[i], spec.ShowIf[i + 1]));
                            Conditional.Add(panelKey);
                        }
                        if (spec.HideIf != null && spec.HideIf.Count >= 2)
                        {
                            for (int i = 0; i + 1 < spec.HideIf.Count; i += 2)
                                rule.HideIf.Add((spec.HideIf[i], spec.HideIf[i + 1]));
                            Conditional.Add(panelKey);
                        }

                        info.propertiesInfo[panelKey] = new PropertyInfo(dict, info);
                        Injected.Add(panelKey);
                        RulesByPanelKey[panelKey] = rule;
                        added++;
                    }
                    catch (Exception e)
                    {
                        log?.Invoke($"decoration param '{spec.Name}' rejected: {e}");
                    }
                }
            }

            if (added > 0)
                log?.Invoke($"decoration params: {added} added to {NativeType}");
            else if (backed == 0)
                log?.Invoke("decoration params: no decoration-backed event is registered");
        }

        internal static bool EvaluateRule(string panelKey, LevelEvent ev)
        {
            if (string.IsNullOrEmpty(panelKey) || !RulesByPanelKey.TryGetValue(panelKey, out var rule))
                return true;
            if (ev == null) return false;

            string img = null;
            try { img = ev.GetString("decorationImage"); } catch { }
            if (!string.Equals(img, rule.Marker, StringComparison.OrdinalIgnoreCase))
                return false;

            foreach (var cond in rule.ShowIf)
            {
                if (!MatchesParam(ev, rule.Manifest, cond.ParamName, cond.ExpectedValue))
                    return false;
            }
            foreach (var cond in rule.HideIf)
            {
                if (MatchesParam(ev, rule.Manifest, cond.ParamName, cond.ExpectedValue))
                    return false;
            }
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
                if (!RulesByPanelKey.ContainsKey(__instance.name)) return;
                __result = EvaluateRule(__instance.name, __0);
            }
        }
    }
}
