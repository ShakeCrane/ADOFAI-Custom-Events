using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ADOFAI;
using HarmonyLib;
using PEV.Loading;
using PEV.Objects;
using PEV.Registry;
using PEV.Runtime;
using PEV.Storage;
using UnityEngine;
using UnityModManagerNet;

namespace PEV.Core
{
    /// <summary>
    /// Entry point for the PEV v2 host.
    /// Registers host patches, loads per-package settings and SHA-256 trust records.
    /// </summary>
    public static class Plugin
    {
        private const string HarmonyId = "org.shakecrane.pev.core.v2";
        private const string HostAssemblyName = "PEV.Host.ADOFAI";
        private const string HostBootstrapTypeName = "PEV.Host.ADOFAI.HostBootstrap";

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

            // The game-facing services now live in PEV.Host.ADOFAI next to this assembly.
            // Load it by absolute path and fail closed: Core never falls back to a half-host.
            Assembly hostAssembly;
            try
            {
                hostAssembly = LoadHostAssembly(entry.Path);
            }
            catch (Exception e)
            {
                Log("FATAL: PEV.Host.ADOFAI could not be loaded from the PEV.Core directory: " + e);
                return false;
            }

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
                ResourceScopeRegistry.BindMainThread();
                InstallHost(hostAssembly, entry.Path);
                harmony.PatchAll(Assembly.GetExecutingAssembly());
                harmony.PatchAll(hostAssembly);
                HostRuntimeGateway.Runtime.ObjectHostInstall();
            }
            catch (Exception e)
            {
                Log("FATAL: Harmony patch failed; rolling back all patches cleanly: " + e);
                try { harmony.UnpatchAll(HarmonyId); } catch { }
                HostRuntimeGateway.Clear();
                return false;
            }
#if PEV_DIAGNOSTICS
            Diagnostics.V2Harness.Configure(entry.Path);
#endif
            Log("PEV.Core " + CoreServices.Instance.CoreVersion + " ready");
            return true;
        }

        private static Assembly LoadHostAssembly(string hostDirectory)
        {
            string hostPath = Path.GetFullPath(Path.Combine(hostDirectory, HostAssemblyName + ".dll"));
            if (!File.Exists(hostPath))
                throw new FileNotFoundException("PEV.Host.ADOFAI.dll is missing from the PEV.Core install directory.", hostPath);
            Assembly assembly = Assembly.LoadFrom(hostPath);
            var identity = assembly.GetName();
            if (!string.Equals(identity.Name, HostAssemblyName, StringComparison.Ordinal))
                throw new BadImageFormatException("unexpected PEV host assembly identity: " + identity.FullName);
            if (assembly.GetType(HostBootstrapTypeName, throwOnError: false) == null)
                throw new TypeLoadException("PEV.Host.ADOFAI has no " + HostBootstrapTypeName + " entry point.");
            Log("PEV.Host.ADOFAI " + identity.Version + " loaded from " + hostPath);
            return assembly;
        }

        private static void InstallHost(Assembly hostAssembly, string hostDirectory)
        {
            Type bootstrap = hostAssembly.GetType(HostBootstrapTypeName, throwOnError: true);
            MethodInfo install = bootstrap.GetMethod("Install", BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(string), typeof(Action<string>) }, null);
            if (install == null || install.ReturnType != typeof(bool))
                throw new MissingMethodException(HostBootstrapTypeName, "Install(string, Action<string>)");
            bool installed;
            try
            {
                installed = (bool)install.Invoke(null, new object[] { hostDirectory, (Action<string>)Log });
            }
            catch (TargetInvocationException e)
            {
                throw new InvalidOperationException("PEV.Host.ADOFAI install threw: " + (e.InnerException ?? e), e);
            }
            if (!installed || !HostRuntimeGateway.IsInstalled)
                throw new InvalidOperationException("PEV.Host.ADOFAI did not install its runtime services.");
            Log("PEV.Host.ADOFAI services installed");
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
        // Decode also runs for import previews, export, and twice for v7 charts.
        // Only the outer, successful scnGame.LoadLevel may change the live session.
        public static void Postfix(LevelData __instance, Dictionary<string, object> dict, LoadResult status)
        {
            if (status == LoadResult.Successful) ChartPackages.Prepare(__instance, dict);
        }

        internal static void Activate(LevelData level)
        {
            try { Restore(level); }
            catch (Exception e)
            {
                // The host has committed this document. Restoring just the old LevelData would
                // pair the old rows with a different package table. Protect all history copies.
                const string message = "PEV 无法完整恢复当前谱面。已阻止写入，请重新打开原文件。";
                ChartDependencies.Get(level).WriteBlockReason = message;
                Plugin.Log(message + " " + e);
                HostRuntimeGateway.Runtime.ReportAdd("Restore", message);
                HostRuntimeGateway.Runtime.ReportSchedule();
            }
        }

        private static void Restore(LevelData level)
        {
            LevelStorage.Clear();
            HostRuntimeGateway.Runtime.ReportReset();
            var summary = LevelStorage.Restore(level);
            ChartPackages.RefreshActive(level);
            foreach (var p in summary.Problems) Plugin.Log("  " + p);
            HostRuntimeGateway.Runtime.ReportAddFrom(summary);
            ChartPackages.AddProblems(level);
            HostRuntimeGateway.Runtime.ReportSchedule();
            HostRuntimeGateway.Runtime.ObjectHostOpen(level, ChartPackages.CurrentChartDirectory, ADOBase.editor);
            if (EventRegistry.All.Count == 0) return;
            RuntimeHost.RebuildForLevel(level);
                HostRuntimeGateway.Runtime.PreviewMarkDirty(null);
        }
    }

    [HarmonyPatch(typeof(scnGame), "LoadLevel")]
    public static class ChartLoadPatch
    {
        private sealed class Attempt
        {
            internal LevelData Previous;
            internal ChartPackages.LoadContext Context;
            internal string Path;
            internal bool WasLoading;
        }

        private static void Prefix(scnGame __instance, string levelPath, out Attempt __state)
        {
            __state = null;
            if (ChartPackages.Exporting || !ReferenceEquals(scnGame.instance, __instance)) return;
            // Decode mutates settings and arrays even on failure. Keep the old document untouched.
            var candidate = new LevelData();
            __state = new Attempt { Previous = __instance.levelData, Path = __instance.levelPath, WasLoading = __instance.isLoading,
                Context = ChartPackages.Begin(candidate, levelPath) };
            __instance.levelData = candidate;
        }

        private static void Postfix(Attempt __state, ref bool __result, LoadResult status)
        {
            if (__state != null) __result = __state.Context.Succeeded = __result && status == LoadResult.Successful;
        }

        private static Exception Finalizer(scnGame __instance, Exception __exception, Attempt __state, ref bool __result)
        {
            if (__state == null) return __exception;
            var ctx = __state.Context;
            bool commit = __exception == null && ctx.Succeeded && ctx.Parent == null && ctx.Root != null;
            try
            {
                if (ChartPackages.End(ctx, commit))
                {
                    DecodePatch.Activate(ctx.Level);
                    return __exception;
                }
            }
            catch (Exception e)
            {
                Plugin.Log("Failed to activate chart: " + e);
                __exception = e;
            }
            __result = false;
            __instance.levelData = __state.Previous;
            __instance.levelPath = __state.Path;
            __instance.isLoading = __state.WasLoading;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(scnGame), "OnDestroy")]
    internal static class ChartUnloadPatch
    {
        private static void Prefix(scnGame __instance)
        {
            if (!ReferenceEquals(scnGame.instance, __instance)) return;
            try { HostRuntimeGateway.Runtime.ObjectHostClose(); ChartPackages.Unload(); }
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
                if (EventRegistry.All.Count == 0) return;
                RuntimeHost.RebuildFromEditor();
                Plugin.Log("runtime re-armed for editor playback");
            }
            catch (Exception e) { Plugin.Log("play re-arm failed: " + e); }
        }
    }

    [HarmonyPatch(typeof(scnEditor), "NewLevel")]
    internal static class EditorNewLevelPatch
    {
        [ThreadStatic] private static scnEditor _creating;
        [ThreadStatic] private static string _path;
        [ThreadStatic] internal static string PreparedPath;

        private static void Prefix(scnEditor __instance)
        {
            _creating = __instance;
            _path = null;
            PreparedPath = null;
        }

        // Abort before NewLevel clears either the document or its undo stack. On this
        // host a cancelled file picker already has exactly the exit path we need.
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var instruction in instructions)
            {
                yield return instruction;
                if (instruction.operand is MethodInfo m && m.Name == "SaveFile" && m.ReturnType == typeof(string))
                    yield return CodeInstruction.Call(typeof(EditorNewLevelPatch), nameof(PrepareFile));
            }
        }

        private static string PrepareFile(string path)
        {
                if (string.IsNullOrEmpty(path) || _creating == null ||
                    !HostRuntimeGateway.Runtime.ExportManifestHasExtension(_creating.levelData))
                return path;
            try
            {
                string target = (string)AccessTools.Method(typeof(scnEditor), "SanitizeLevelPath").Invoke(_creating, new object[] { path });
                if (!target.EndsWith(".adofai")) target += ".adofai";
                var blank = new LevelData();
                blank.Setup();
                HostRuntimeGateway.Runtime.WriteChartAtomic(target, blank.Encode());
                PreparedPath = target;
                return path;
            }
            catch (Exception e)
            {
                _creating.ShowNotification(RDString.Get("editor.notification.savingFailed") + ": " + e.Message, null, 6f);
                return null;
            }
        }

        [HarmonyPatch(typeof(scnEditor), "SaveLevelAs")]
        private static class NewFilePatch
        {
            // NewLevel invokes SaveLevelAs before Setup and clearing the old lists. Defer the
            // first write so an empty new chart never receives the previous chart's metadata.
            private static bool Prefix(scnEditor __instance, bool newLevel, string path)
            {
                if (!newLevel || !ReferenceEquals(_creating, __instance) || string.IsNullOrEmpty(path)) return true;
                _path = path;
                return false;
            }
        }

        private static Exception Finalizer(scnEditor __instance, Exception __exception)
        {
            string path = _path;
            _path = null;
            _creating = null;
            try
            {
                if (__exception != null || path == null) return __exception; // cancelled
            HostRuntimeGateway.Runtime.ObjectHostClose();
                ChartPackages.NewDocument(__instance.levelData, path);
                DecodePatch.Activate(__instance.levelData);
                __instance.SaveLevelAs(true, path);
                return null;
            }
            finally { PreparedPath = null; }
        }
    }

    [HarmonyPatch(typeof(scnEditor), "Start")]
    public static class EditorReadyPatch
    {
        public static void Postfix(scnEditor __instance)
        {
            try
            {
                var level = __instance.levelData;
                if (level != null && !ChartPackages.IsCurrent(level) && !__instance.isLoading)
                {
                    ChartPackages.NewDocument(level);
                    DecodePatch.Activate(level);
                }
                foreach (var line in HostRuntimeGateway.Runtime.ReportDetails()) Plugin.Log("  " + line);
                HostRuntimeGateway.Runtime.ReportShowIfNeeded();
            }
            catch (Exception e) { Plugin.Log("report failed: " + e); }
        }
    }

    [HarmonyPatch(typeof(scnEditor), "UndoOrRedo")]
    internal static class ObjectUndoPatch
    {
        private static void Prefix(scnEditor __instance, out LevelData __state) => __state = __instance.levelData;

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(scnEditor __instance, LevelData __state)
        {
            var level = __instance.levelData;
            if (ReferenceEquals(level, __state)) return;
                HostRuntimeGateway.Runtime.ObjectHostOpen(level, ChartPackages.CurrentChartDirectory, __instance);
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
            LevelStorage.MaterializeEncodedDecorationTags(__instance, __result);
            LevelStorage.ValidateDecorations(__instance, __result);
            var summary = LevelStorage.Bake(__instance, actions);
            ChartDependencies.Write(__instance, __result);
            if (summary.Written > 0 || summary.RemovedStale > 0)
                Plugin.Log($"encode: {summary}");
        }
    }
}
