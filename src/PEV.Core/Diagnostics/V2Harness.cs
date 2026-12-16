#if PEV_DIAGNOSTICS
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ADOFAI;
using HarmonyLib;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Editor;
using PEV.Contracts.Output;
using PEV.Core;
using PEV.Editor;
using PEV.Loading;
using PEV.Model;
using PEV.Output;
using PEV.Registry;
using PEV.Runtime;
using PEV.Storage;
using UnityEngine;

namespace PEV.Diagnostics
{
    /// <summary>
    /// End-to-end real-game v2.0 verification harness (compiled only when IncludeDiagnostics=true).
    /// Activated exclusively when environment variable PEV_V2_HARNESS_CHART points to a test chart.
    /// </summary>
    internal sealed class V2Harness : MonoBehaviour
    {
        private static bool _configured;
        private static string _chartPath;
        private static string _reportPath;
        private readonly List<(string Name, bool Pass, string Detail)> _results = new List<(string, bool, string)>();

        internal static void Configure(string modPath)
        {
            if (_configured) return;
            _configured = true;
            _chartPath = Environment.GetEnvironmentVariable("PEV_V2_HARNESS_CHART");
            _reportPath = Environment.GetEnvironmentVariable("PEV_V2_HARNESS_OUT");
            if (string.IsNullOrEmpty(_chartPath) || string.IsNullOrEmpty(_reportPath)) return;

            Plugin.Log("V2Harness armed: chart=" + _chartPath);
            var go = new GameObject("PEV.V2Harness");
            DontDestroyOnLoad(go);
            go.AddComponent<V2Harness>();
        }

        private void Start() => StartCoroutine(RunSuite());

        private void Record(string name, bool pass, string detail)
        {
            _results.Add((name, pass, detail));
            Plugin.Log($"[V2TEST] {(pass ? "PASS" : "FAIL")} {name}: {detail}");
        }

        private IEnumerator RunSuite()
        {
            // Wait until ADOFAI startup finishes and scene is ready
            float waitStart = Time.unscaledTime;
            while (GCS.levelEventsInfo == null && Time.unscaledTime - waitStart < 30f)
                yield return null;
            yield return new WaitForSecondsRealtime(1.5f);

            // 1. Core purity & contract check
            Record("V2-BOOT-PURE",
                CoreServices.Instance.CoreVersion == "2.0.0" &&
                CoreServices.Instance.ContractVersion == 2 &&
                EventRegistry.All.Count == 0,
                $"core={CoreServices.Instance.CoreVersion} contract={CoreServices.Instance.ContractVersion} builtinEvents={EventRegistry.All.Count}");

            // Enter editor scene
            if (ADOBase.editor == null)
            {
                UnityEngine.SceneManagement.SceneManager.LoadScene("scnEditor");
                float t0 = Time.unscaledTime;
                while ((ADOBase.editor == null || ADOBase.editor.isLoading) && Time.unscaledTime - t0 < 30f)
                    yield return null;
                yield return new WaitForSecondsRealtime(1.0f);
            }

            var editor = ADOBase.editor;
            if (editor == null)
            {
                Record("V2-EDITOR-READY", false, "scnEditor failed to load");
                FinishAndQuit();
                yield break;
            }
            Record("V2-EDITOR-READY", true, "scnEditor loaded");

            // 2. Clear trust store and open chart -> Light Tier loads silently, Native Tier blocked pending SHA-256!
            foreach (var rec in Plugin.Trust.TrustedRecords.ToList())
                Plugin.Trust.Revoke(rec.Sha256);

            editor.OpenLevel(_chartPath);
            yield return WaitEditorReady(editor);

            bool lightLoaded =
                EventRegistry.TryGetById("pev.camera-warp", out _) &&
                EventRegistry.TryGetById("pev.screen-shake", out _) &&
                EventRegistry.TryGetById("pev.pulse", out _);
            bool nativeBlocked =
                !EventRegistry.TryGetById("pev.black-hole", out _) &&
                !EventRegistry.TryGetById("pev.color-grading", out _) &&
                !EventRegistry.TryGetById("pev.video", out _) &&
                !EventRegistry.TryGetById("pev.noise-field", out _);
            int pendingCount = Plugin.Trust.Pending.Count;
            bool allHaveSha = Plugin.Trust.Pending.All(p => !string.IsNullOrEmpty(p.Sha256) && p.Sha256.Length == 64);

            Record("V2-TRUST-GATE-BLOCK",
                lightLoaded && nativeBlocked && pendingCount == 4 && allHaveSha,
                $"lightLoaded={lightLoaded} nativeBlocked={nativeBlocked} pending={pendingCount} sha64={allHaveSha}");

            // 3. Approve all 4 SHA-256 hashes permanently & reload chart
            foreach (var req in Plugin.Trust.Pending.ToList())
                Plugin.Trust.ApprovePermanently(req);

            editor.OpenLevel(_chartPath);
            yield return WaitEditorReady(editor);

            string[] expectedIds =
            {
                "pev.camera-warp", "pev.screen-shake", "pev.pulse",
                "pev.black-hole", "pev.color-grading", "pev.video",
                "pev.noise-field", "pev.noise-field-state"
            };
            bool allRegistered = expectedIds.All(id => EventRegistry.TryGetById(id, out _));
            int activeNativeModules = ChartPackages.Active.Count(p => p.NativeModule != null);
            bool zeroPending = Plugin.Trust.Pending.Count == 0;

            Record("V2-TRUST-GATE-APPROVE",
                allRegistered && activeNativeModules == 4 && zeroPending,
                $"all8={allRegistered} nativeModules={activeNativeModules} pending={Plugin.Trust.Pending.Count}");

            // 4. Decoration panel cleanliness & empty default tag
            var level = editor.levelData;
            var nfType = (LevelEventType)PEV.Util.StableId.FromEventId("pev.noise-field");
            int beforeDecoCount = level.decorations.Count;
            editor.AddEventAtSelected(nfType);
            yield return null;

            var nfRow = level.decorations.Count > beforeDecoCount ? level.decorations[level.decorations.Count - 1] : null;
            bool hasNoSyntheticKey = nfRow != null && !nfRow.GetData().ContainsKey("__pevUid");
            bool emptyTag = nfRow != null && string.IsNullOrEmpty(nfRow.GetString("tag"));
            bool customImgHidden = false, customMaskHidden = false, vanillaImgShown = false;
            if (nfRow != null && DecorationParams.TryGetNativeInfo(out var decoInfo))
            {
                customImgHidden = !decoInfo.propertiesInfo["decorationImage"].CheckIfShown(nfRow, null);
                customMaskHidden = !decoInfo.propertiesInfo["maskingTarget"].CheckIfShown(nfRow, null);
                var vanillaRow = new LevelEvent(0, LevelEventType.AddDecoration);
                vanillaImgShown = decoInfo.propertiesInfo["decorationImage"].CheckIfShown(vanillaRow, null);
            }
            Record("V2-DECORATION-PANEL-CLEAN",
                nfRow != null && hasNoSyntheticKey && emptyTag && customImgHidden && customMaskHidden && vanillaImgShown,
                $"noSynthKey={hasNoSyntheticKey} emptyTag={emptyTag} imgHidden={customImgHidden} maskHidden={customMaskHidden} vanillaImg={vanillaImgShown}");

            // 5. Real editor 10 -> 20 batch duplication test
            for (int i = 0; i < 9; i++)
            {
                editor.AddEventAtSelected(nfType);
            }
            yield return null;

            var nfRowsBefore = level.decorations.Where(d => LevelStorage.TryGetData(d, out var dt) && dt.Id == "pev.noise-field").ToList();
            editor.DeselectAllDecorations();
            foreach (var r in nfRowsBefore)
                editor.SelectDecoration(r, jumpToDecoration: false, showPanel: false, ignoreDeselection: true);

            Exception dupEx = null;
            try
            {
                var dupMethod = AccessTools.Method(typeof(scnEditor), "DuplicateDecorations");
                dupMethod?.Invoke(editor, null);
            }
            catch (Exception e) { dupEx = e; }
            yield return null;

            var nfRowsAfter = level.decorations.Where(d => LevelStorage.TryGetData(d, out var dt) && dt.Id == "pev.noise-field").ToList();
            var uniqueUids = new HashSet<string>(nfRowsAfter.Select(r => LevelStorage.TryGetData(r, out var dt) ? dt.Uid : ""));
            var uniqueDataObjs = new HashSet<EventInstanceData>(nfRowsAfter.Select(r => LevelStorage.TryGetData(r, out var dt) ? dt : null));
            int liveVisuals = 0;
            foreach (var uid in uniqueUids)
                if (CoreServices.Instance.DecorationVisuals.TryGetVisual(new PEV.Contracts.Storage.EventUid(uid), out _)) liveVisuals++;

            // Save & reopen to prove persistence of all 20 independent decorations
            string savedPath = Path.Combine(Path.GetDirectoryName(_chartPath), "v2_roundtrip_test.adofai");
            File.WriteAllText(savedPath, editor.levelData.Encode());
            yield return null;
            editor.OpenLevel(savedPath);
            yield return WaitEditorReady(editor);

            var reopenedRows = editor.levelData.decorations.Where(d => LevelStorage.TryGetData(d, out var dt) && dt.Id == "pev.noise-field").ToList();
            var reopenedUids = new HashSet<string>(reopenedRows.Select(r => LevelStorage.TryGetData(r, out var dt) ? dt.Uid : ""));

            Record("V2-DUPLICATE-10TO20",
                dupEx == null && nfRowsAfter.Count == 20 && uniqueUids.Count == 20 && uniqueDataObjs.Count == 20 &&
                liveVisuals == 20 && reopenedRows.Count == 20 && reopenedUids.Count == 20,
                $"ex={dupEx?.Message ?? "none"} rows={nfRowsAfter.Count} uids={uniqueUids.Count} data={uniqueDataObjs.Count} live={liveVisuals} reopened={reopenedRows.Count}/{reopenedUids.Count}");

            // 6. Atomic Undo/Redo transaction test on ColorGrading action event
            var addEventMethod = AccessTools.Method(typeof(scnEditor), "AddEvent", new[] { typeof(int), typeof(LevelEventType) });
            var cgType = (LevelEventType)PEV.Util.StableId.FromEventId("pev.color-grading");
            addEventMethod?.Invoke(editor, new object[] { 1, cgType });
            yield return null;
            var cgEv = editor.levelData.levelEvents.LastOrDefault(e => e.eventType == cgType);
            bool undoRedoOk = false;
            string undoDetail = "";
            if (cgEv != null && LevelStorage.TryCreateMutation(cgEv, out var cgMut, out _))
            {
                float initialExp = cgMut.GetFloat("exposure", 0f);
                using (CoreServices.Instance.Editor.BeginTransaction("test-exposure"))
                {
                    cgMut.Set("exposure", 2.25f);
                }
                yield return null;
                float afterSet = cgEv.GetFloat("exposure");
                editor.Undo();
                yield return null;
                var afterUndoEv = editor.levelData.levelEvents.LastOrDefault(e => e.eventType == cgType);
                float afterUndo = afterUndoEv != null ? afterUndoEv.GetFloat("exposure") : -999f;
                editor.Redo();
                yield return null;
                var afterRedoEv = editor.levelData.levelEvents.LastOrDefault(e => e.eventType == cgType);
                float afterRedo = afterRedoEv != null ? afterRedoEv.GetFloat("exposure") : -999f;
                undoRedoOk = Mathf.Abs(initialExp) < 0.01f && Mathf.Abs(afterSet - 2.25f) < 0.01f &&
                             Mathf.Abs(afterUndo) < 0.01f && Mathf.Abs(afterRedo - 2.25f) < 0.01f;
                undoDetail = $"init={initialExp} set={afterSet} undo={afterUndo} redo={afterRedo}";
            }
            Record("V2-UNDO-REDO-ATOMIC", undoRedoOk, undoDetail);

            // 7. Camera arbitration test (multi-owner additive composition + clean restore)
            var cam = CoreServices.Instance.DecorationVisuals.MainCamera;
            Vector3 basePos = cam != null ? cam.transform.position : Vector3.zero;
            var chA = CoreServices.Instance.CameraArbitrator.AcquireAdditiveChannel("ownerA");
            var chB = CoreServices.Instance.CameraArbitrator.AcquireAdditiveChannel("ownerB");
            CoreServices.Instance.CameraArbitrator.SetAdditiveDelta(chA, new CameraTransformDelta { PositionOffset = new Vector2(1.5f, 0f), ZoomMultiplier = 1f });
            CoreServices.Instance.CameraArbitrator.SetAdditiveDelta(chB, new CameraTransformDelta { PositionOffset = new Vector2(0f, 2.5f), ZoomMultiplier = 1f });
            yield return new WaitForEndOfFrame();
            Vector3 combinedDelta = cam != null ? (cam.transform.position - basePos) : Vector3.zero;
            chA.Dispose();
            chB.Dispose();
            yield return new WaitForEndOfFrame();
            Vector3 restoredDelta = cam != null ? (cam.transform.position - basePos) : Vector3.zero;
            Record("V2-CAMERA-ARBITRATION",
                cam != null && Mathf.Abs(combinedDelta.x - 1.5f) < 0.05f && Mathf.Abs(combinedDelta.y - 2.5f) < 0.05f && restoredDelta.magnitude < 0.05f,
                $"combined=({combinedDelta.x:F2},{combinedDelta.y:F2}) restored={restoredDelta.magnitude:F4}");

            // 8. CameraPass fault isolation test
            int pass1Count = 0, pass3Count = 0;
            var p1 = CoreServices.Instance.CameraPasses.RegisterPass(
                new CameraPassDescriptor("p1", "ok1", CameraTargetKind.Main, CameraPassStage.AfterPost, 10),
                (s, d, _) => { pass1Count++; Graphics.Blit(s, d); });
            var p2 = CoreServices.Instance.CameraPasses.RegisterPass(
                new CameraPassDescriptor("p2", "boom", CameraTargetKind.Main, CameraPassStage.AfterPost, 20),
                (s, d, _) => throw new InvalidOperationException("intentional test fault"));
            var p3 = CoreServices.Instance.CameraPasses.RegisterPass(
                new CameraPassDescriptor("p3", "ok3", CameraTargetKind.Main, CameraPassStage.AfterPost, 30),
                (s, d, _) => { pass3Count++; Graphics.Blit(s, d); });
            yield return new WaitForEndOfFrame();
            yield return new WaitForEndOfFrame();
            p1.Dispose(); p2.Dispose(); p3.Dispose();
            Record("V2-CAMERAPASS-ISOLATION",
                pass1Count >= 1 && pass3Count >= 1,
                $"pass1={pass1Count} pass3={pass3Count} (faulting pass2 isolated)");

            // 9. Audio ducking arbitration test
            float origVol = ADOBase.conductor?.song != null ? ADOBase.conductor.song.volume : -1f;
            bool audioDuckOk = false;
            string audioDetail = "no song AudioSource";
            if (ADOBase.conductor?.song != null)
            {
                ADOBase.conductor.song.volume = 0.8f;
                var d1 = CoreServices.Instance.Audio.RequestSongDuck("audA", 0.5f);
                float v1 = ADOBase.conductor.song.volume;
                var d2 = CoreServices.Instance.Audio.RequestSongDuck("audB", 0.0f);
                float v2 = ADOBase.conductor.song.volume;
                d2.Dispose();
                float v3 = ADOBase.conductor.song.volume;
                d1.Dispose();
                float v4 = ADOBase.conductor.song.volume;
                audioDuckOk = Mathf.Abs(v1 - 0.4f) < 0.01f && Mathf.Abs(v2) < 0.01f &&
                              Mathf.Abs(v3 - 0.4f) < 0.01f && Mathf.Abs(v4 - 0.8f) < 0.01f;
                audioDetail = $"v1={v1:F2} v2={v2:F2} v3={v3:F2} restored={v4:F2}";
                ADOBase.conductor.song.volume = origVol;
            }
            Record("V2-AUDIO-DUCK-ARBITRATION", audioDuckOk, audioDetail);

            // 10. Control arbitration stack test
            var cLow = CoreServices.Instance.Controls.SetOverride("o1", "test.key", "low", priority: 1);
            var cHigh = CoreServices.Instance.Controls.SetOverride("o2", "test.key", "high", priority: 10);
            CoreServices.Instance.Controls.TryGetEffective("test.key", out var eff1);
            cHigh.Dispose();
            CoreServices.Instance.Controls.TryGetEffective("test.key", out var eff2);
            CoreServices.Instance.Controls.ClearOwner("o1");
            bool anyLeft = CoreServices.Instance.Controls.TryGetEffective("test.key", out _);
            Record("V2-CONTROL-ARBITRATION",
                Equals(eff1, "high") && Equals(eff2, "low") && !anyLeft,
                $"eff1={eff1} eff2={eff2} cleared={!anyLeft}");

            // 11. Live playback with all 7 events + BlackHole + Video + NoiseFieldState + Rewind
            var bhType = (LevelEventType)PEV.Util.StableId.FromEventId("pev.black-hole");
            var cwType = (LevelEventType)PEV.Util.StableId.FromEventId("pev.camera-warp");
            var ssType = (LevelEventType)PEV.Util.StableId.FromEventId("pev.screen-shake");
            var puType = (LevelEventType)PEV.Util.StableId.FromEventId("pev.pulse");
            var nfsType = (LevelEventType)PEV.Util.StableId.FromEventId("pev.noise-field-state");
            editor.AddEventAtSelected(bhType);
            addEventMethod?.Invoke(editor, new object[] { 1, cwType });
            addEventMethod?.Invoke(editor, new object[] { 2, ssType });
            addEventMethod?.Invoke(editor, new object[] { 2, puType });
            addEventMethod?.Invoke(editor, new object[] { 2, nfsType });
            yield return null;

            bool playOk = true;
            string playErr = "ok";
            try { editor.Play(); }
            catch (Exception e) { playOk = false; playErr = e.Message; }
            yield return new WaitForSecondsRealtime(1.5f);

            try { editor.SwitchToEditMode(); }
            catch (Exception e) { playOk = false; playErr = "stop: " + e.Message; }
            yield return new WaitForSecondsRealtime(0.5f);

            Record("V2-ALL7-LIVE-PLAY-AND-REWIND", playOk, playErr);

            // 12. Clean unload verification
            ChartPackages.Unload();
            LevelStorage.Clear();
            Record("V2-UNLOAD-CLEAN",
                ChartPackages.Active.Count == 0 && LevelStorage.AttachedCount == 0 && EventRegistry.All.Count == 0,
                $"activePkgs={ChartPackages.Active.Count} attached={LevelStorage.AttachedCount} reg={EventRegistry.All.Count}");

            try { if (File.Exists(savedPath)) File.Delete(savedPath); } catch { }
            FinishAndQuit();
        }

        private IEnumerator WaitEditorReady(scnEditor editor)
        {
            yield return null;
            float t0 = Time.unscaledTime;
            while (editor != null && editor.isLoading && Time.unscaledTime - t0 < 20f)
                yield return null;
            yield return new WaitForSecondsRealtime(0.4f);
        }

        private void FinishAndQuit()
        {
            int pass = _results.Count(r => r.Pass);
            int fail = _results.Count(r => !r.Pass);
            var lines = new List<string> { $"SUMMARY pass={pass} fail={fail} total={_results.Count}" };
            foreach (var r in _results)
                lines.Add($"{(r.Pass ? "PASS" : "FAIL")}\t{r.Name}\t{r.Detail}");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_reportPath)));
                File.WriteAllLines(_reportPath, lines);
            }
            catch (Exception e) { Plugin.Log("failed writing harness report: " + e); }
            Environment.Exit(fail == 0 ? 0 : 1);
        }
    }
}
#endif
