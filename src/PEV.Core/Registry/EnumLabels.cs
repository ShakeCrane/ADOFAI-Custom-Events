using System;
using System.Collections.Generic;
using ADOFAI;
using PEV.Model;
using SA.GoogleDoc;
using UnityEngine;

namespace PEV.Registry
{
    /// <summary>
    /// Puts a manifest's option captions into the game's own localization table.
    ///
    /// A parameter row is localized by writing customLabel before the PropertyInfo is built,
    /// but the dropdown *entries* have no such channel. PropertiesPanel hands the control to
    /// EnumSetup, which turns localizeEnumStrings on for every real enum, and its items then
    /// ask RDString.GetEnumValue for their text — customLabels is only consulted when that
    /// flag is off, which never happens here. So the only way an option reads in the author's
    /// language is for the key GetEnumValue looks up to exist.
    ///
    /// That key is "enum." + enumTypeString + "." + value, with enumTypeString being the
    /// manifest's type literal minus the "Enum:" prefix — assembly qualification included,
    /// because that is exactly what the panel passes through. Keying on our own reverse-domain
    /// type name keeps the entry from colliding with any of the game's enums; the shared
    /// "enum.common.<value>" fallback is deliberately not written.
    ///
    /// The table is filled once, at RDString.Setup, and never rebuilt afterwards, so an entry
    /// added here survives a language switch for the rest of the session.
    /// </summary>
    public static class EnumLabels
    {
        // Do not shadow built-in enum translations. Each installation owns an added key in
        // that particular dictionary, not any future value at the same address.
        private static readonly List<Action> Withdraw = new List<Action>();

        internal static void ClearChart()
        {
            foreach (var remove in Withdraw) remove();
            Withdraw.Clear();
        }
        private static bool _rdStringReady;

        /// <summary>
        /// Writes every option caption this manifest declares. Safe to call repeatedly and safe
        /// to call before the game has touched its localization table.
        /// </summary>
        public static int Register(ParamSpec spec, Action<string> log = null)
        {
            if (spec?.ResolvedType == null || spec.OptionLabels.Count == 0) return 0;
            string enumType = spec.ResolvedType.Substring("Enum:".Length).Trim();

            // Setup is what populates the section dictionaries. Run once per session instead of
            // re-invoking RDString.Setup() on every registered enum parameter.
            if (!_rdStringReady)
            {
                try { RDString.Setup(); _rdStringReady = true; }
                catch (Exception e) { log?.Invoke($"enum labels for '{spec.Name}': RDString.Setup failed: {e.Message}"); }
            }

            // GetEnumValue falls through to enum.common when the current language lacks a key;
            // it does not consult the English section. Materialize the manifest fallback in every
            // supported language so both bare options and partial translations survive a switch.
            int written = 0;
            foreach (var lang in RDString.AvailableLanguages)
            {
                try
                {
                    var section = Localization.Client.GetFullSectionLocalization(lang);
                    if (section == null) continue;
                    string locale = lang.ToString();
                    foreach (var option in spec.OptionLabels)
                    {
                        if (string.IsNullOrEmpty(option.Key)) continue;
                        string key = "enum." + enumType + "." + option.Key;
                        if (section.ContainsKey(key)) continue;
                        string caption = option.ResolveLabel(locale);
                        section.Add(key, caption);
                        Withdraw.Add(() =>
                        {
                            if (section.TryGetValue(key, out var current) && ReferenceEquals(current, caption)) section.Remove(key);
                        });
                        written++;
                    }
                }
                catch (Exception e)
                {
                    log?.Invoke($"enum labels for '{spec.Name}' ({lang}) not set: {e.Message}");
                }
            }

            if (written > 0) Verify(spec, enumType, log);
            return written;
        }

        /// <summary>
        /// Reads the captions back the way the dropdown does, so a key that landed in the wrong
        /// dictionary shows up as a wrong label in the harness rather than as an English
        /// dropdown next session.
        /// </summary>
        public static string ReadCaptions(string enumType, IEnumerable<string> values)
        {
            if (string.IsNullOrEmpty(enumType) || values == null) return "";
            var parts = new List<string>();
            foreach (var v in values)
            {
                string caption = RDString.GetEnumValue(enumType, v);
                parts.Add(v + "=" + (string.IsNullOrEmpty(caption) ? "<none>" : caption));
            }
            return string.Join(" ", parts);
        }

        private static void Verify(ParamSpec spec, string enumType, Action<string> log)
        {
            if (log == null) return;
            foreach (var option in spec.OptionLabels)
            {
                string expect = option.ResolveLabel(RDString.language.ToString());
                string got = RDString.GetEnumValue(enumType, option.Key);
                if (got != expect)
                    log($"enum label mismatch: {option.Key} expected '{expect}' got '{got}'");
            }
        }

    }
}
