using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ADOFAI;
using HarmonyLib;
using PEV.Loading;
using PEV.Registry;
using PEV.Runtime;
using PEV.Storage;
using UnityEngine;
using UnityModManagerNet;

namespace PEV.Core
{
    /// <summary>
    /// PEV.Core 2.0 pure micro-core entry point.
    /// Registers host patches, loads per-package settings and SHA-256 trust records.
    /// Contains zero feature-specific behavior.
    /// </summary>
    public static class Plugin
    {
        private const string HarmonyId = "org.shakecrane.pev.core.v2";

        public static UnityModManager.ModEntry Mod;
        public static bool Verbose = true;
        internal static EventGlobalSettings EventSettings = new EventGlobalSettings();
        internal static TrustGate Trust = new TrustGate();

        private static string _settingsPath;
        private static string _trustPath;
        private static string _logPath;

        public static bool Load(UnityModManager.ModEntry entry)
        {
            Mod = entry;
            _logPath = Path.Combine(entry.Path, "pev-core.log");
            TryResetLog();

            NativeModuleLoader.EnsureResolverInstalled();

            EventSettings = new EventGlobalSettings();
            _settingsPath = Path.Combine(entry.Path, "event-settings.json");
            try { EventSettings.Load(_settingsPath); }
            catch (Exception e) { Log("event settings load failed; original file preserved: " + e.Message); }

            Trust = new TrustGate();
            _trustPath = Path.Combine(entry.Path, "trusted-modules.json");
            Trust.Load(_trustPath);

            entry.OnGUI = OnGUI;
            entry.OnSaveGUI = OnSaveGUI;

            var harmony = new Harmony(HarmonyId);
            try
            {
                harmony.PatchAll(Assembly.GetExecutingAssembly());
            }
            catch (Exception e)
            {
                Log("FATAL: Harmony patch failed; rolling back all patches cleanly: " + e);
                try { harmony.UnpatchAll(HarmonyId); } catch { }
                return false;
            }
#if PEV_DIAGNOSTICS
            Diagnostics.V2Harness.Configure(entry.Path);
#endif
            Log("PEV.Core 2.0 micro-core patched (pure host, zero built-in features)");
            return true;
        }

        private static void OnGUI(UnityModManager.ModEntry entry)
        {
            DrawEventSettings();
            DrawTrustedModules();
        }

        internal static void DrawEventSettings()
        {
            string locale;
            try { locale = RDString.language.ToString(); } catch { locale = "English"; }
            foreach (var manifest in EventRegistry.All.OrderBy(m => m.LocaleName(locale), StringComparer.Ordinal))
            {
                if (manifest.GlobalSettings.Count == 0) continue;
                GUILayout.Label(manifest.LocaleName(locale));
                foreach (var setting in manifest.GlobalSettings)
                {
                    bool current = EventSettings.Get(manifest, setting);
                    bool selected = GUILayout.Toggle(current, setting.Label(locale));
                    if (selected != current)
                    {
                        try { EventSettings.Set(manifest, setting, selected); }
                        catch (Exception e) { Log("event setting change failed: " + e.Message); }
                    }
                }
            }
        }

        private static void DrawTrustedModules()
        {
            if (!string.IsNullOrEmpty(Trust.LastError))
                GUILayout.Label("⚠ " + Trust.LastError);
            if (Trust.HasRevokedActiveWarning)
                GUILayout.Label("提示：已撤销正在运行模块的信任记录，已加载的程序集将在重启游戏后彻底卸载。");

            var records = Trust.TrustedRecords.ToList();
            if (records.Count == 0) return;

            GUILayout.Space(8);
            GUILayout.Label($"已信任的原生事件包指纹（{records.Count}）：");
            foreach (var rec in records)
            {
                GUILayout.BeginHorizontal();
                string shortHash = rec.Sha256.Length > 16 ? rec.Sha256.Substring(0, 16) + "..." : rec.Sha256;
                GUILayout.Label($"{rec.EventName} ({rec.FileName})  [{shortHash}]");
                if (GUILayout.Button("撤销信任", GUILayout.Width(80)))
                    Trust.Revoke(rec.Sha256);
                GUILayout.EndHorizontal();
            }
        }

        private static void OnSaveGUI(UnityModManager.ModEntry entry)
        {
            try { EventSettings.Save(_settingsPath); }
            catch (Exception e) { Log("settings save failed: " + e.Message); }
        }

        public static void Log(string message)
        {
            try
            {
                if (_logPath != null)
                    File.AppendAllText(_logPath, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message + Environment.NewLine);
            }
            catch { }
            if (Verbose) UnityEngine.Debug.Log("[PEV2] " + message);
        }

        private static void TryResetLog()
        {
            try { if (_logPath != null) File.WriteAllText(_logPath, ""); } catch { }
        }
    }

    [HarmonyPatch(typeof(ADOStartup), "SetupLevelEventsInfo")]
    public static class PublishPatch
    {
        public static void Postfix()
        {
            try { EventRegistry.PublishToGame(Plugin.Log); }
            catch (Exception e) { Plugin.Log("publish failed: " + e); }
        }
    }

    [HarmonyPatch(typeof(scnEditor), "LoadEditorProperties")]
    public static class IconPatch
    {
        public static void Prefix()
        {
            try { EventRegistry.EnsureAllIcons(Plugin.Log); }
            catch (Exception e) { Plugin.Log("icon pass failed: " + e); }
            try { Registry.DecorationParams.Publish(Plugin.Log); }
            catch (Exception e) { Plugin.Log("decoration param publish failed: " + e); }
        }
    }

    [HarmonyPatch(typeof(LevelData), "Decode")]
    public static class DecodePatch
    {
        public static void Prefix(LevelData __instance, Dictionary<string, object> dict)
        {
            try { ChartPackages.Prepare(__instance, dict); }
            catch (Exception e) { Plugin.Log("chart package discovery failed: " + e); }
        }

        public static void Postfix(LevelData __instance, LoadResult status)
        {
            if (ChartPackages.Exporting || status != LoadResult.Successful || !ChartPackages.IsCurrent(__instance)) return;
            try
            {
                LevelStorage.Clear();
                Editor.EditorReport.Reset();

                var summary = LevelStorage.Restore(__instance);
                Plugin.Log($"decode: {summary}");
                foreach (var p in summary.Problems) Plugin.Log("  " + p);
                Editor.EditorReport.AddFrom(summary);
                ChartPackages.AddProblems(__instance);
                Editor.EditorReport.Schedule();

                if (EventRegistry.All.Count > 0) RuntimeHost.Ensure().Rebuild(__instance);
                Editor.EditorPreviewHost.MarkDirty(null);
            }
            catch (Exception e) { Plugin.Log("decode failed: " + e); }
        }
    }

    [HarmonyPatch(typeof(scnGame), "LoadLevel")]
    public static class ChartLoadPatch
    {
        private static void Prefix(scnGame __instance, string levelPath, out ChartPackages.LoadContext __state) =>
            __state = ChartPackages.Begin(__instance.levelData, levelPath);
        private static void Postfix(bool __result, ChartPackages.LoadContext __state) { if (__state != null) __state.Succeeded = __result; }
        private static Exception Finalizer(Exception __exception, ChartPackages.LoadContext __state)
        {
            ChartPackages.End(__state, __exception == null && __state != null && __state.Succeeded);
            return __exception;
        }
    }

    [HarmonyPatch(typeof(scnGame), "OnDestroy")]
    internal static class ChartUnloadPatch
    {
        private static void Prefix(scnGame __instance)
        {
            if (!ReferenceEquals(scnGame.instance, __instance)) return;
            try { ChartPackages.Unload(); }
            catch (Exception e) { Plugin.Log("chart cleanup failed: " + e); }
            finally { LevelStorage.Clear(); }
        }
    }

    [HarmonyPatch(typeof(LevelData), "Copy")]
    public static class ChartCopyPatch
    {
        private static void Postfix(LevelData __instance, LevelData __result) => ChartDependencies.Copy(__instance, __result);
    }

    [HarmonyPatch(typeof(scnEditor), "Play")]
    public static class EditorPlayPatch
    {
        public static void Postfix()
        {
            try
            {
                RuntimeHost.RebuildFromEditor();
                Plugin.Log("runtime re-armed for editor playback");
            }
            catch (Exception e) { Plugin.Log("play re-arm failed: " + e); }
        }
    }

    [HarmonyPatch(typeof(scnEditor), "NewLevel")]
    internal static class EditorNewLevelPatch
    {
        private static void Prefix(scnEditor __instance, out (LevelData Level, int EventCount, string Path) __state)
        {
            var lvl = __instance?.levelData;
            int cnt = (lvl?.levelEvents?.Count ?? 0) + (lvl?.decorations?.Count ?? 0);
            string path = null;
            try { path = ADOBase.levelPath; } catch { }
            __state = (lvl, cnt, path);
        }

        private static void Postfix(scnEditor __instance, (LevelData Level, int EventCount, string Path) __state)
        {
            try
            {
                // If the user cancelled the NewLevel dialog, the existing LevelData and path remain intact.
                // Never unload active chart packages or wipe LevelStorage on a cancelled NewLevel!
                var curLvl = __instance?.levelData;
                string curPath = null;
                try { curPath = ADOBase.levelPath; } catch { }
                int curCnt = (curLvl?.levelEvents?.Count ?? 0) + (curLvl?.decorations?.Count ?? 0);

                bool levelReplaced = !ReferenceEquals(curLvl, __state.Level);
                bool pathCleared = !string.IsNullOrEmpty(__state.Path) && string.IsNullOrEmpty(curPath);
                bool eventsWiped = __state.EventCount > 0 && curCnt == 0;
                if (!levelReplaced && !pathCleared && !eventsWiped)
                    return;

                ChartPackages.Unload();
                LevelStorage.Clear();
                Plugin.Log("session cleared on confirmed NewLevel");
            }
            catch (Exception e) { Plugin.Log("NewLevel cleanup failed: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(scnEditor), "Start")]
    public static class EditorReadyPatch
    {
        public static void Postfix()
        {
            try
            {
                foreach (var line in Editor.EditorReport.Details()) Plugin.Log("  " + line);
                Editor.EditorReport.ShowIfNeeded();
            }
            catch (Exception e) { Plugin.Log("report failed: " + e); }
        }
    }

    [HarmonyPatch(typeof(LevelData), "EncodeToDictionary")]
    public static class EncodePatch
    {
        public static void Prefix(LevelData __instance)
        {
            LevelStorage.SyncDecorations(__instance);
        }

        public static void Postfix(LevelData __instance, ref Dictionary<string, object> __result)
        {
            if (__result == null) return;
            List<Dictionary<string, object>> actions = null;
            if (__result.TryGetValue("actions", out var raw) && raw != null)
            {
                actions = raw as List<Dictionary<string, object>>;
                if (actions == null && __instance?.levelEvents != null &&
                    __instance.levelEvents.Any(e => e != null && LevelStorage.TryGetData(e, out _)))
                {
                    throw new InvalidOperationException(
                        $"Cannot save chart: unexpected encoded actions container type '{raw.GetType().FullName}'; aborting save to avoid writing unbaked virtual event IDs.");
                }
            }
            var summary = LevelStorage.Bake(__instance, actions);
            ChartDependencies.Write(__instance, __result);
            if (summary.Written > 0 || summary.RemovedStale > 0)
                Plugin.Log($"encode: {summary}");
        }
    }
}
