using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ADOFAI;
using HarmonyLib;
using PEV.Registry;
using PEV.Storage;
using UnityEngine;

namespace PEV.Tests
{
    public sealed partial class NoiseProbe
    {
        // Runs against real historical .event packages supplied through -EventDir
        // (dist/release-2.0.0 or dist/release-2.1.0). It verifies that the current final
        // Core/Host still registers those packages, inserts their virtual event types,
        // saves, reloads and exports without rewriting the package files.
        private IEnumerator LegacyPackages()
        {
            var ids = new[] { "pev.black-hole", "pev.camera-warp", "pev.color-grading",
                "pev.noise-field", "pev.noise-field-state", "pev.pulse", "pev.screen-shake", "pev.video" };
            // Packages supplied through -EventDir live in the scenario directory; the chart
            // must sit beside them so the normal chart-directory package scan finds them.
            string dir = Loc("scenario");
            Directory.CreateDirectory(dir);
            string chart = Path.Combine(dir, "legacy-packages-level.adofai");
            File.WriteAllText(chart, new LevelData().Encode());
            _editor.OpenLevel(chart);
            yield return Ready();
            float wait = Time.realtimeSinceStartup;
            while (!EventRegistry.TryGetById("pev.noise-field", out _) &&
                   Time.realtimeSinceStartup - wait < 10f) yield return null;
            foreach (var id in ids) Require(EventRegistry.TryGetById(id, out _), "legacy package registered " + id);
            foreach (var id in ids)
            {
                _editor.SelectFloor(_editor.floors[Math.Min(1, _editor.floors.Count - 1)], false);
                _editor.AddEventAtSelected(EventRegistry.GetVirtualType(id));
                yield return null;
                Write("legacy_package_added=" + id);
            }
            _editor.DeselectAllDecorations();
            _editor.SaveState();
            _editor.SaveLevel();
            yield return new WaitForSecondsRealtime(0.5f);
            string saved = File.ReadAllText(chart);
            Require(saved.Length > 100, "legacy package chart saved");
            File.WriteAllText(Loc("legacy-packages-saved.adofai"), saved);
            _editor.OpenLevel(chart);
            yield return Ready();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            void Scan(List<LevelEvent> list)
            {
                if (list == null) return;
                foreach (var row in list)
                    if (LevelStorage.TryGetData(row, out var data)) seen.Add(data.Id);
            }
            Scan(_editor.levelData.levelEvents);
            Scan(_editor.levelData.decorations);
            foreach (var id in ids) Require(seen.Contains(id), "legacy package chart reloaded " + id);
            var method = AccessTools.Method(typeof(scnEditor), "GetExportLevelFiles", new[] { typeof(string) });
            var files = (List<string>)method.Invoke(_editor, new object[] { Loc("legacy-packages-export") });
            Require(files != null && files.Count > 0, "legacy package chart exported");
            Write("legacy_packages_export_files=" + string.Join(",", files.Select(Path.GetFileName).OrderBy(x => x)));
            Write("LEGACY_PACKAGES_DONE");
        }
    }
}
