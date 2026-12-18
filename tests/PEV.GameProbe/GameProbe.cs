using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using ADOFAI;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityModManagerNet;

namespace PEV.Tests
{
    // Only install in a disposable game copy. No references to PEV.Core or PEV.Contracts.
    public sealed class GameProbe : MonoBehaviour
    {
        private static string root, mode, report;
        private static string dialogPath;
        private scnEditor editor;
        private static string Location(params string[] path) => Path.Combine(root, Path.Combine(path));

        public static bool Load(UnityModManager.ModEntry entry)
        {
            root = Environment.GetEnvironmentVariable("PEV_GAME_PROBE_DIR");
            mode = Environment.GetEnvironmentVariable("PEV_GAME_PROBE_MODE");
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(mode) || !File.Exists(Location(".isolated"))) return false;
            report = Location(mode + ".txt");
            File.WriteAllText(report, "START " + mode + "\n");
            var harmony = new Harmony("pev.tests.isolated");
            foreach (var name in new[] { "UpdateLastUsedFolder", "UpdateLastOpenedLevel" })
            {
                var method = AccessTools.Method(typeof(Persistence), name);
                if (method != null) harmony.Patch(method, prefix: new HarmonyMethod(typeof(GameProbe), nameof(Skip)));
            }
            if (mode == "diagnostics") return true;
            if (mode == "create" || mode == "world")
            {
                var save = AccessTools.Method(typeof(UnityFileDialog.FileBrowser), "SaveFile",
                    new[] { typeof(string), typeof(string), typeof(string), typeof(string[]), typeof(string) });
                harmony.Patch(save, prefix: new HarmonyMethod(typeof(GameProbe), nameof(FakeSaveDialog)));
            }
            var go = new GameObject("PEV.Tests.GameProbe");
            DontDestroyOnLoad(go);
            go.AddComponent<GameProbe>();
            return true;
        }

        private static bool Skip() => false;
        private static bool FakeSaveDialog(ref string __result)
        {
            if (dialogPath == null) return true;
            __result = dialogPath;
            return false;
        }
        private static void Require(bool ok, string text)
        {
            if (!ok) throw new InvalidOperationException(text);
            Write("PASS " + text);
        }
        private static void Write(string msg) => File.AppendAllText(report, msg + "\n");

        private IEnumerator Start()
        {
            Application.runInBackground = true;
            var run = Run();
            while (true)
            {
                try
                {
                    if (!run.MoveNext()) { Write("DONE"); break; }
                }
                catch (Exception ex) { Write("FAIL " + ex); break; }
                yield return run.Current;
            }
            Application.Quit();
        }

        private IEnumerator Ready()
        {
            yield return null;
            float start = Time.realtimeSinceStartup;
            while ((ADOBase.editor == null || ADOBase.editor.isLoading || !ADOBase.editor.initialized) &&
                   Time.realtimeSinceStartup - start < 20) yield return null;
            yield return new WaitForSecondsRealtime(0.5f);
        }

        private string[] Export(string label)
        {
            string folder = Location(mode + "-stage-" + label);
            var method = AccessTools.Method(typeof(scnEditor), "GetExportLevelFiles", new[] { typeof(string) });
            var files = ((List<string>)method.Invoke(editor, new object[] { folder })).Distinct().ToArray();
            var archive = Location(mode + "-" + label + ".adozip");
            var unpack = Location(mode + "-unpack-" + label);
            ZipUtils.Zip(archive, files);
            Directory.CreateDirectory(unpack);
            ZipUtils.Unzip(archive, unpack);
            return Directory.GetFiles(unpack).Select(Path.GetFileName).OrderBy(x => x).ToArray();
        }

        private void Sample(string label)
        {
            string state = "events=" + editor.events.Count + ";decos=" + editor.decorations.Count +
                ";catalog=" + GCS.levelEventsInfo.Count + ";audio=" + AudioListener.volume +
                ";time=" + Time.timeScale + ";orthographic=" + Camera.main?.orthographicSize;
            Write(label + " " + state);
            Write(label + " hitMargins=" + string.Join(",", new[] { 0.0, .028, -.061, .13 }.Select(t =>
                scrMisc.GetHitMarginInSec((Difficulty)1, t, 120f, 1f, 1d).ToString())));
            // A hidden D3D back buffer may not present; also record an explicit render from the game camera.
            var camera = Camera.main;
            var target = camera.targetTexture;
            var active = RenderTexture.active;
            var output = RenderTexture.GetTemporary(960, 540, 24);
            var frame = new Texture2D(output.width, output.height, TextureFormat.RGB24, false);
            try
            {
                camera.targetTexture = output;
                camera.Render();
                RenderTexture.active = output;
                frame.ReadPixels(new Rect(0, 0, output.width, output.height), 0, 0);
                frame.Apply();
                File.WriteAllBytes(Location(mode + "-" + label + "-camera.png"), frame.EncodeToPNG());
            }
            finally
            {
                camera.targetTexture = target;
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(output);
                Destroy(frame);
            }
        }

        private static void Module(string command)
        {
            var mod = UnityModManager.modEntries.Single(m => m.Info.Id == "PEV.Proof");
            mod.Assembly.GetType("Proof.PathModule", true).GetMethod("Exercise").Invoke(null, new object[] { command });
            Write("PASS object " + command);
        }

        private IEnumerator Run()
        {
            while (GCS.levelEventsInfo == null) yield return null;
            yield return new WaitForSecondsRealtime(3f);
            SceneManager.LoadScene("scnEditor");
            yield return Ready();
            editor = ADOBase.editor;
            Require(editor != null && editor.initialized && !editor.isLoading, "editor initialized");
            string clean = Location("plain", "level.adofai");
            string original = Location("empty.adofai");
            string chart = Location("objects", "level.adofai");
            string packages = Location("packages", "level.adofai");
            if (mode == "vanilla")
            {
                var level = new LevelData();
                File.WriteAllText(original, level.Encode());
                foreach (var p in new[] { clean, packages, chart })
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(p));
                    File.Copy(original, p, true);
                }
                var comment = new LevelEvent(1, LevelEventType.EditorComment);
                comment["comment"] = "@PEV2x ordinary text";
                level.levelEvents.Add(comment);
                File.WriteAllText(clean, level.Encode());
                var fx = new LevelData();
                void Action(string id, string version, string uid, bool enabled)
                {
                    var ev = new LevelEvent(1, LevelEventType.EditorComment) { active = enabled };
                    ev["comment"] = "@PEV2 {\"id\":\"" + id + "\",\"pkg\":\"" + id + "\",\"v\":\"" +
                        version + "\",\"uid\":\"" + uid + "\",\"p\":{}}";
                    fx.levelEvents.Add(ev);
                }
                Action("demo.probe.lens", "1.0.0", "lens1", true);
                Action("demo.probe.lens", "1.0.0", "lens2", false);
                Action("pev.screen-shake", "2.0.0", "shake", true);
                Action("pev.pulse", "2.0.0", "pulse", true);
                File.WriteAllText(packages, fx.Encode());
            }

            if (mode == "vanilla" || mode == "core" || mode == "return" || mode == "vanilla-return")
            {
                if (mode == "return" || mode == "vanilla-return")
                {
                    editor.OpenLevel(packages);
                    yield return Ready();
                    if (mode == "return")
                    {
                        Require(editor.events.Count == 4 && editor.events.All(e => e.eventType != LevelEventType.EditorComment) &&
                            editor.events.Count(e => e.active) == 3, "three script types restored with disabled action");
                        var files = Export("scripts");
                        Require(new[] { "Trace.event", "Pulse.event", "ScreenShake.event" }.All(files.Contains), "export includes scripts");
                    }
                    else Require(editor.events.All(e => e.eventType == LevelEventType.EditorComment), "native carriers");
                    editor.Play();
                    yield return new WaitForSecondsRealtime(0.6f);
                    yield return new WaitForEndOfFrame();
                    Sample("scripts");
                    if (mode == "return") Require(Camera.main.orthographicSize > 6f, "new script applied camera zoom");
                    editor.SwitchToEditMode();
                    yield return Ready();
                }
                editor.OpenLevel(clean);
                yield return Ready();
                Require(editor.events.Any(e => e.eventType == LevelEventType.EditorComment &&
                    e.GetString("comment") == "@PEV2x ordinary text"), "native comment retained");
                editor.SaveState();
                editor.events[0]["comment"] = "changed";
                editor.Undo();
                Require(editor.events[0].GetString("comment") == "@PEV2x ordinary text", "native undo");
                editor.SaveLevel();
                var saved = File.ReadAllText(clean);
                File.WriteAllText(Location(mode + "-saved.adofai"), saved);
                Require(!saved.Contains("\"pev\""), "no extra root inserted");
                Write("files=" + string.Join(",", Export("plain")));
                yield return new WaitForEndOfFrame();
                Sample("edit");
                editor.Play();
                yield return new WaitForSecondsRealtime(0.5f);
                Require(editor.playMode, "play mode entered");
                yield return new WaitForEndOfFrame();
                Sample("play");
                editor.SwitchToEditMode();
                yield return Ready();
                Require(!editor.playMode, "play mode exited");
                yield return new WaitForEndOfFrame();
                Sample("back");
                yield return new WaitForSecondsRealtime(0.3f);
                yield break;
            }

            if (mode == "world")
            {
                // Only the sublevel has extensions. Neither a running module nor an editor row
                // on the main level can tell the exporter what has to travel with this file.
                string dir = Location("world");
                string main = Path.Combine(dir, "level.adofai");
                string sub = Path.Combine(dir, "level1.adofai");
                string asset = Path.Combine(dir, "art", "curve.bin");
                Directory.CreateDirectory(Path.GetDirectoryName(asset));
                File.Copy(clean, main, true);
                foreach (string file in Directory.GetFiles(Path.GetDirectoryName(packages), "*.event"))
                    File.Copy(file, Path.Combine(dir, Path.GetFileName(file)), true);
                string json = File.ReadAllText(packages);
                const string partition = @"""pev"": {""schema"":2,""packages"":[],""objects"":{""schema"":1,""records"":[{
                    ""type"":""PEV.Proof/path"",""uid"":""only-in-sub"",""version"":1,""payload"":""1,2;5,5"",""assets"":[{
                    ""path"":""art/curve.bin"",""required"":true,""sha256"":""BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD""}]}]}},";
                File.WriteAllText(sub, json.Insert(json.IndexOf('{') + 1, partition));
                editor.OpenLevel(main);
                yield return Ready();
                var before = editor.levelData;
                dialogPath = Location("world.adozip");
                File.WriteAllText(dialogPath, "previous archive");
                editor.ExportLevel(false);
                Require(File.ReadAllText(dialogPath) == "previous archive", "missing required dependency leaves archive intact");
                File.WriteAllBytes(asset, new byte[] { 97, 98, 100 });
                editor.ExportLevel(false);
                Require(File.ReadAllText(dialogPath) == "previous archive", "wrong SHA leaves archive intact");
                File.WriteAllBytes(asset, new byte[] { 97, 98, 99 });
                editor.ExportLevel(false);
                Require(ReferenceEquals(before, editor.levelData) && editor.events.Count == 1 &&
                    editor.events[0].GetString("comment") == "@PEV2x ordinary text", "export preserved current main document");
                string unpack = Location("world-unpacked");
                ZipUtils.Unzip(dialogPath, unpack);
                Require(new[] { "main.adofai", "sub1.adofai", "Trace.event", "Pulse.event", "ScreenShake.event", "art/curve.bin" }
                    .All(name => File.Exists(Path.Combine(unpack, name))) && File.ReadAllText(Path.Combine(unpack, "art/curve.bin")) == "abc" &&
                    File.ReadAllText(Path.Combine(unpack, "sub1.adofai")) == File.ReadAllText(sub), "sublevel-only packages and nested asset roundtrip");
                editor.OpenLevel(Path.Combine(unpack, "sub1.adofai"));
                yield return Ready();
                Require(editor.events.Count == 4 && editor.events.All(x => x.eventType != LevelEventType.EditorComment), "sublevel restored all actions");
                yield break;
            }

            if (mode == "save")
            {
                var path = Location("save-check.adofai");
                File.Copy(clean, path, true);
                editor.OpenLevel(path);
                yield return Ready();
                var prior = editor.levelData;
                var before = File.ReadAllBytes(path);
                editor.SaveState();
                editor.events[0]["comment"] = "newest unsaved edit";
                var reload = AccessTools.Method("PEV.Loading.ChartPackages:ReloadCurrentChartAfterTrustChange");
                var dirty = AccessTools.Field(typeof(scnEditor), "_unsavedChanges");
                Require((bool)dirty.GetValue(editor), "unsaved edit marked dirty");
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    reload.Invoke(null, null);
                yield return Ready();
                Require(ReferenceEquals(editor.levelData, prior) && (bool)dirty.GetValue(editor) &&
                    editor.events[0].GetString("comment") == "newest unsaved edit" && before.SequenceEqual(File.ReadAllBytes(path)),
                    "write failure kept document, pending edit and old file");
                AccessTools.Method(typeof(scnEditor), "CloseNotificationPopup").Invoke(editor, null);
                reload.Invoke(null, null);
                yield return Ready();
                Require(!ReferenceEquals(prior, editor.levelData) && !(bool)dirty.GetValue(editor) &&
                    File.ReadAllText(path).Contains("newest unsaved edit") && editor.events[0].GetString("comment") == "newest unsaved edit",
                    "verified write permitted reload");
                yield break;
            }

            editor.OpenLevel(chart);
            yield return Ready();
            Require(editor.events.Count == 0 && editor.decorations.Count == 0, "no event carriers");
            if (mode == "create")
            {
                Module("empty");
                Module("legacy");
                Module("create");
                Module("edit");
                editor.Undo();
                Module("undone");
                editor.Redo();
                Module("redone");
                byte[] beforeSave = File.ReadAllBytes(chart);
                using (File.Open(chart, FileMode.Open, FileAccess.Read, FileShare.Read)) editor.SaveLevel();
                Require(File.ReadAllBytes(chart).SequenceEqual(beforeSave) &&
                    !Directory.EnumerateFiles(Path.GetDirectoryName(chart), ".pev-*.tmp").Any(), "atomic replace failure preserved destination");
                AccessTools.Method(typeof(scnEditor), "CloseNotificationPopup").Invoke(editor, null);
                Module("redone");
                editor.SaveLevel();
                Require(File.ReadAllText(chart).Contains("PEV.Proof/path"), "object persisted");
                editor.OpenLevel(clean);
                yield return Ready();
                Module("empty");
                editor.OpenLevel(chart);
                yield return Ready();
                Module("restored");
                Module("conflict");
                var temporary = new LevelData();
                temporary.LoadLevel(clean, out var status);
                Require(status == LoadResult.Successful, "temporary chart decode");
                Module("same");
                string invalid = Location("bad.adofai");
                File.WriteAllText(invalid, "{\"settings\":{\"version\":99999}}");
                var old = editor.levelData;
                var game = scnGame.instance;
                bool loading = game.isLoading;
                string oldPath = game.levelPath;
                Require(!game.LoadLevel(invalid, out _) && ReferenceEquals(old, editor.levelData) &&
                    oldPath == game.levelPath && loading == game.isLoading, "failed load kept document, path and loading state");
                Module("same");
                dialogPath = "";
                editor.NewLevel();
                Module("same");
                dialogPath = Location("created.adofai");
                File.WriteAllText(dialogPath, "locked target");
                using (File.Open(dialogPath, FileMode.Open, FileAccess.Read, FileShare.Read)) editor.NewLevel();
                Require(File.ReadAllText(dialogPath) == "locked target" && oldPath == game.levelPath,
                    "new file write failure preserved previous document and target");
                Module("same");
                editor.NewLevel();
                yield return Ready();
                Module("empty");
                Require(!File.ReadAllText(dialogPath).Contains("PEV.Proof/path"), "new file contains no old objects");
                dialogPath = null;
            }
            else if (mode == "absent")
            {
                Require(UnityModManager.modEntries.All(m => m.Info.Id != "PEV.Proof"), "provider not installed");
                var before = File.ReadAllText(chart);
                editor.SaveLevel();
                Require(before == File.ReadAllText(chart) && before.Contains("PEV.Proof/path"), "missing provider byte-identical save");
                var files = Export("objects");
                Require(files.Contains("main.adofai") && files.Contains("curve.bin"), "archive contains object dependency");
            }
            else if (mode == "restore")
            {
                Module("restored");
                editor.OpenLevel(Location("absent-unpack-objects", "main.adofai"));
                yield return Ready();
                Module("restored");
                editor.Play();
                yield return new WaitForSecondsRealtime(0.6f);
                Module("playing");
                editor.SwitchToEditMode();
                yield return Ready();
                Module("restored");
                string path = Location("relocated", "saved.adofai");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(path), "curve.bin"), "wrong");
                editor.SaveLevelAs(false, path);
                yield return Ready();
                Module("suspended");
                Require(File.ReadAllText(path).Contains("PEV.Proof/path"), "preserved records with mismatched destination asset");
                File.Copy(Location("objects", "curve.bin"), Path.Combine(Path.GetDirectoryName(path), "curve.bin"), true);
                editor.OpenLevel(path);
                yield return Ready();
                Module("relocated");
                Require(File.ReadAllText(path).Contains("PEV.Proof/path"), "object saved under new path");
            }
            else throw new ArgumentException(mode);
        }
    }
}
