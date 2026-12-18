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
                CoreServices.Instance.CoreVersion == "2.1.0" &&
                CoreServices.Instance.ContractVersion == 2 &&
                EventRegistry.All.Count == 0,
                $"core={CoreServices.Instance.CoreVersion} contract={CoreServices.Instance.ContractVersion} builtinEvents={EventRegistry.All.Count}");

            // Enter editor scene
            if (ADOBase.editor == null)
            {
                ADOBase.loader.LoadSceneWithTransition(WipeDirection.StartsFromRight, "scnEditor");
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
            EditorProbes.Run(Record);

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
                allRegistered && activeNativeModules == 0 && zeroPending && ChartPackages.Active.Count == 0,
                $"all8={allRegistered} idleModules={activeNativeModules} pending={Plugin.Trust.Pending.Count}");

            // 4. Decoration panel cleanliness & empty default tag
            var level = editor.levelData;
            var nfType = EventRegistry.GetVirtualType("pev.noise-field");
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
            var originalRowToUid = nfRowsBefore.ToDictionary(r => r, r => LevelStorage.TryGetData(r, out var dt) ? dt.Uid : "");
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
            bool originalsKeptUid = originalRowToUid.All(kv => LevelStorage.TryGetData(kv.Key, out var dt) && dt.Uid == kv.Value);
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
                dupEx == null && originalsKeptUid && nfRowsAfter.Count == 20 && uniqueUids.Count == 20 && uniqueDataObjs.Count == 20 &&
                liveVisuals == 20 && reopenedRows.Count == 20 && reopenedUids.Count == 20,
                $"ex={dupEx?.Message ?? "none"} origKeptUid={originalsKeptUid} rows={nfRowsAfter.Count} uids={uniqueUids.Count} data={uniqueDataObjs.Count} live={liveVisuals} reopened={reopenedRows.Count}/{reopenedUids.Count}");

            // 6. Atomic Undo/Redo transaction test on ColorGrading action event
            var addEventMethod = AccessTools.Method(typeof(scnEditor), "AddEvent", new[] { typeof(int), typeof(LevelEventType) });
            var cgType = EventRegistry.GetVirtualType("pev.color-grading");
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
                if (afterRedoEv != null) cgEv = afterRedoEv;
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
            int pass1Count = 0, pass2Count = 0, pass3Count = 0;
            var p1 = CoreServices.Instance.CameraPasses.RegisterPass(
                new CameraPassDescriptor("p1", "ok1", CameraTargetKind.Main, CameraPassStage.AfterPost, 10),
                (s, d, _) => { pass1Count++; Graphics.Blit(s, d); });
            var p2 = CoreServices.Instance.CameraPasses.RegisterPass(
                new CameraPassDescriptor("p2", "boom", CameraTargetKind.Main, CameraPassStage.AfterPost, 20),
                (s, d, _) => { pass2Count++; throw new InvalidOperationException("intentional test fault"); });
            var p3 = CoreServices.Instance.CameraPasses.RegisterPass(
                new CameraPassDescriptor("p3", "ok3", CameraTargetKind.Main, CameraPassStage.AfterPost, 30),
                (s, d, _) => { pass3Count++; Graphics.Blit(s, d); });
            yield return new WaitForEndOfFrame();
            yield return new WaitForEndOfFrame();
            // A hidden game window may not present. Exercise the actual camera and its image effects.
            if (cam != null)
            {
                var oldTarget = cam.targetTexture;
                var buffer = RenderTexture.GetTemporary(256, 144, 24);
                try { cam.targetTexture = buffer; cam.Render(); }
                finally { cam.targetTexture = oldTarget; RenderTexture.ReleaseTemporary(buffer); }
            }
            p1.Dispose(); p2.Dispose(); p3.Dispose();
            Record("V2-CAMERAPASS-ISOLATION",
                pass1Count >= 1 && pass2Count >= 1 && pass3Count == pass1Count,
                $"pass1={pass1Count} pass2={pass2Count} pass3={pass3Count}");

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

            // 10. Control arbitration stack + real Harmony/gameplay enforcement test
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

            // 10b. Live enforcement of ControlKeys (JudgeScale, NoFail, CameraZoom, HitsoundVolume, InputLocked)
            var baseMargin = scrMisc.GetHitMarginInSec(Difficulty.Normal, 0.14, 120f, 1f, 1.0);
            var hJudge = CoreServices.Instance.Controls.SetOverride("enf", ControlKeys.JudgeScale, 4.0);
            var wideMargin = scrMisc.GetHitMarginInSec(Difficulty.Normal, 0.14, 120f, 1f, 1.0);
            hJudge.Dispose();
            var restoredMargin = scrMisc.GetHitMarginInSec(Difficulty.Normal, 0.14, 120f, 1f, 1.0);
            bool judgeEnforced = wideMargin != baseMargin && restoredMargin == baseMargin;

            bool origNoFail = ADOBase.controller != null && ADOBase.controller.noFail;
            var hNoFail = CoreServices.Instance.Controls.SetOverride("enf", ControlKeys.NoFail, !origNoFail);
            bool flippedNoFail = ADOBase.controller != null && ADOBase.controller.noFail == !origNoFail;
            hNoFail.Dispose();
            bool restoredNoFail = ADOBase.controller != null && ADOBase.controller.noFail == origNoFail;

            float origHsVol = ADOBase.conductor != null ? ADOBase.conductor.hitSoundVolume : -1f;
            var hHsVol = CoreServices.Instance.Controls.SetOverride("enf", ControlKeys.HitsoundVolume, 0.25f);
            bool setHsVol = ADOBase.conductor != null && Mathf.Abs(ADOBase.conductor.hitSoundVolume - 0.25f) < 0.01f;
            hHsVol.Dispose();
            bool restoredHsVol = ADOBase.conductor != null && Mathf.Abs(ADOBase.conductor.hitSoundVolume - origHsVol) < 0.01f;

            float origOrtho = cam != null && cam.orthographic ? cam.orthographicSize : 0f;
            var hZoom = CoreServices.Instance.Controls.SetOverride("enf", ControlKeys.CameraZoom, 1.5f);
            yield return new WaitForEndOfFrame();
            float zoomedOrtho = cam != null && cam.orthographic ? cam.orthographicSize : 0f;
            hZoom.Dispose();
            yield return new WaitForEndOfFrame();
            float restoredOrtho = cam != null && cam.orthographic ? cam.orthographicSize : 0f;
            bool zoomEnforced = origOrtho > 0f && Mathf.Abs(zoomedOrtho - origOrtho * 1.5f) < 0.05f &&
                                Mathf.Abs(restoredOrtho - origOrtho) < 0.05f;

            var hLock = CoreServices.Instance.Controls.SetOverride("enf", ControlKeys.InputLocked, true);
            bool lockOn = PEV.Bridge.GameControlArbitratorHost.IsInputLocked();
            hLock.Dispose();
            bool lockOff = !PEV.Bridge.GameControlArbitratorHost.IsInputLocked();

            Record("V2-CONTROL-ENFORCE-LIVE",
                judgeEnforced && flippedNoFail && restoredNoFail && setHsVol && restoredHsVol && zoomEnforced && lockOn && lockOff,
                $"judge=({baseMargin}->{wideMargin}->{restoredMargin}) noFail={flippedNoFail}/{restoredNoFail} hsVol={setHsVol}/{restoredHsVol} zoom={zoomEnforced}({origOrtho:F2}->{zoomedOrtho:F2}->{restoredOrtho:F2}) lock={lockOn}/{lockOff}");

            // 10b2. Pre/post Judgment interceptor + Capabilities + Honest Stats + Structural Editor Ops
            double observedDiff = 0.0;
            var jHandle = CoreServices.Instance.Game.Judgment.Register("test.judge", req =>
            {
                observedDiff = req.TimeDiffSeconds;
                req.OverrideMargin = "XPerfect";
            });
            var interceptedMargin = scrMisc.GetHitMarginInSec(Difficulty.Normal, 0.14, 120f, 1f, 1.0);
            jHandle.Dispose();
            var postDisposeMargin = scrMisc.GetHitMarginInSec(Difficulty.Normal, 0.14, 120f, 1f, 1.0);
            bool capsOk = CoreServices.Instance.HasCapability("judgment.interceptor") &&
                          CoreServices.Instance.HasCapability("export.asset-provider") &&
                          CoreServices.Instance.HasCapability("trust.sha256-immutable");
            bool honestScore = CoreServices.Instance.Game.PlayState.GetStats().LiveScore == null;
            var createdUid = CoreServices.Instance.Editor.CreateInstance("pev.pulse", 3, new Dictionary<string, object> { ["duration"] = 3.5f });
            bool movedOk = createdUid.HasValue && CoreServices.Instance.Editor.MoveInstance(createdUid.Value, 4);
            bool deletedOk = createdUid.HasValue && CoreServices.Instance.Editor.DeleteInstance(createdUid.Value);
            Record("V2-CONTRACTS-EXTENDED",
                interceptedMargin == HitMargin.XPerfect && Math.Abs(observedDiff - 0.14) < 0.001 &&
                postDisposeMargin == baseMargin && capsOk && honestScore && createdUid.HasValue && movedOk && deletedOk,
                $"judge=({interceptedMargin}@{observedDiff:F2}s->{postDisposeMargin}) caps={capsOk} scoreNull={honestScore} crud={createdUid.HasValue}/{movedOk}/{deletedOk}");

            // 10c. InspectorSlotHost MountUnityUi UGUI slot wiring test
            bool uguiMounted = false;
            bool uguiParentedInPanel = false;
            bool uguiActiveOnSelect = false;
            bool uguiHiddenOnDeselect = false;
            {
                var probeWidget = new ProbeUguiWidget();
                var widgetsField = AccessTools.Field(typeof(InspectorSlotHost), "Widgets");
                var mountedType = typeof(InspectorSlotHost).GetNestedType("MountedWidget", System.Reflection.BindingFlags.NonPublic);
                var widgetsList = widgetsField?.GetValue(null) as System.Collections.IList;
                if (widgetsList != null && mountedType != null && cgEv != null)
                {
                    var mw = Activator.CreateInstance(mountedType);
                    AccessTools.Field(mountedType, "PackageId").SetValue(mw, "pev.color-grading");
                    AccessTools.Field(mountedType, "Widget").SetValue(mw, probeWidget);
                    widgetsList.Add(mw);
                    InspectorSlotHost.InvalidateSelection();

                    if (editor.floors != null && editor.floors.Count > 1)
                        editor.SelectFloor(editor.floors[1]);
                    editor.levelEventsPanel.ShowInspector(true, true);
                    editor.levelEventsPanel.ShowPanelOfEvent(cgEv);
                    yield return null;
                    yield return null;
                    uguiMounted = probeWidget.MountedContainer != null;
                    uguiParentedInPanel = probeWidget.MountedContainer != null && probeWidget.MountedContainer.parent != null;
                    uguiActiveOnSelect = probeWidget.MountedContainer != null && probeWidget.MountedContainer.gameObject.activeSelf;

                    var selCheck = editor.levelEventsPanel?.selectedEvent;
                    bool showInspectorCheck = editor.levelEventsPanel != null && editor.levelEventsPanel.showInspector;
                    bool ipActive = editor.levelEventsPanel != null && editor.levelEventsPanel.gameObject.activeInHierarchy;
                    var panelCheck = selCheck != null ? editor.levelEventsPanel?.GetPanelOfType(selCheck) : null;
                    bool panelActive = panelCheck != null && panelCheck.gameObject.activeInHierarchy;
                    EventManifest selMan = null;
                    bool tryMut = selCheck != null && LevelStorage.TryCreateMutation(selCheck, out _, out selMan);
                    string selPkg = selMan?.PackageId ?? "null";

                    editor.levelEventsPanel.ShowInspector(false, true);
                    yield return null;
                    yield return null;
                    uguiHiddenOnDeselect = probeWidget.MountedContainer != null && !probeWidget.MountedContainer.gameObject.activeSelf;

                    widgetsList.Remove(mw);
                    if (probeWidget.MountedContainer != null) UnityEngine.Object.Destroy(probeWidget.MountedContainer.gameObject);
                    Record("V2-INSPECTOR-UGUI-SLOT",
                        uguiMounted && uguiParentedInPanel && uguiActiveOnSelect && uguiHiddenOnDeselect,
                        $"mounted={uguiMounted} parented={uguiParentedInPanel} activeOnSel={uguiActiveOnSelect} hiddenOnDesel={uguiHiddenOnDeselect} (sel={(selCheck != null)} showInsp={showInspectorCheck} ipAct={ipActive} panAct={panelActive} mut={tryMut} pkg={selPkg} editing={EditorHostImpl.IsEditing(editor)})");
                }
                else
                {
                    Record("V2-INSPECTOR-UGUI-SLOT", false, "inspector probe setup failed");
                }
            }

            // 10d. ScriptSandbox sustained multi-frame execution + infinite-loop & OOM fault isolation
            bool sbSustainedOk = false;
            bool sbInfLoopIsolated = false;
            long sbInfLoopMs = -1;
            bool sbMemBombIsolated = false;
            {
                var pkgCtx = ChartPackages.Active.First().Context;
                // Healthy script running across >320ms wall clock & 40 frames (proves Constraints.Reset() works)
                using (var healthy = new ScriptSandbox("test.healthy", "var ticks = 0; function onUpdate(c){ ticks++; pev.controls.set('test.ticks', ticks, 1); }", pkgCtx, CoreServices.Instance))
                {
                    var fctx = new PEV.Contracts.Lifecycle.FrameContext(0.1, 1.0, 0.2, 0.016f, 0.016f, 0, 120f, 1f, false);
                    for (int i = 0; i < 40; i++)
                    {
                        healthy.OnFrameUpdate(fctx);
                        if (i == 20) yield return new WaitForSecondsRealtime(0.32f);
                    }
                    CoreServices.Instance.Controls.TryGetEffective("test.ticks", out var tickVal);
                    sbSustainedOk = !healthy.IsFaulted && tickVal != null && Convert.ToInt32(tickVal) == 40;
                }
                CoreServices.Instance.Controls.ClearOwner("test.healthy");

                // Infinite loop in onUpdate must trip within per-frame budget (~25ms), never freeze
                using (var infLoop = new ScriptSandbox("test.infloop", "function onUpdate(){ while(true){} }", pkgCtx, CoreServices.Instance))
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    infLoop.OnFrameUpdate(new PEV.Contracts.Lifecycle.FrameContext(0.1, 1.0, 0.2, 0.016f, 0.016f, 0, 120f, 1f, false));
                    sw.Stop();
                    sbInfLoopMs = sw.ElapsedMilliseconds;
                    sbInfLoopIsolated = infLoop.IsFaulted && sbInfLoopMs < 180;
                }

                // Memory/statement bomb must trip cleanly without throwing out
                using (var memBomb = new ScriptSandbox("test.membomb", "function onUpdate(){ var a=[]; for(var i=0;i<100000;i++) a.push(new Array(2048)); }", pkgCtx, CoreServices.Instance))
                {
                    memBomb.OnFrameUpdate(new PEV.Contracts.Lifecycle.FrameContext(0.1, 1.0, 0.2, 0.016f, 0.016f, 0, 120f, 1f, false));
                    sbMemBombIsolated = memBomb.IsFaulted;
                }
            }
            Record("V2-JS-SANDBOX-BUDGET-ISOLATION",
                sbSustainedOk && sbInfLoopIsolated && sbMemBombIsolated,
                $"sustained={sbSustainedOk} infLoop={sbInfLoopIsolated}({sbInfLoopMs}ms) memBomb={sbMemBombIsolated}");

            // 10e. ChartExport multi-event PackageId match + String file sidecar + virtual carrier filtering
            string tempLutPath = Path.Combine(Path.GetDirectoryName(_chartPath), "v2_export_test.cube");
            string tempExportDir = Path.Combine(Path.GetDirectoryName(_chartPath), "_v2_export_tmp");
            bool exportOk = false;
            string exportDetail = "";
            var cgCurrent = editor.levelData.levelEvents.Single(e => e.eventType == cgType);
            string lutReason = "no live mutation";
            bool lutSet = LevelStorage.TryCreateMutation(cgCurrent, out var cgExportMut, out _) &&
                          cgExportMut.TrySet("lutFile", "v2_export_test.cube", out lutReason);
            var nfsExportType = EventRegistry.GetVirtualType("pev.noise-field-state");
            addEventMethod?.Invoke(editor, new object[] { 2, nfsExportType });
            // The published v2.0 binary never reported its String reference. Exercise
            // the explicit attachment workaround separately from the provider proof.
            bool legacy = Environment.GetEnvironmentVariable("PEV_V2_LEGACY") == "1";
            if (legacy)
            {
                var attachment = EventRegistry.GetVirtualType("example.chart-attachment");
                addEventMethod.Invoke(editor, new object[] { 2, attachment });
                var row = editor.levelData.levelEvents.Single(e => e.eventType == attachment);
                bool attached = LevelStorage.TryCreateMutation(row, out var mutation, out _) &&
                    mutation.TrySet("path", Path.GetFileName(tempLutPath), out _);
                Record("V2-LEGACY-EXPLICIT-FILE", attached, "extra file declared in a separate script package");
            }
            yield return null;
            try
            {
                File.WriteAllText(tempLutPath, "LUT_3D_SIZE 2\n0 0 0\n1 0 0\n0 1 0\n1 1 0\n0 0 1\n1 0 1\n0 1 1\n1 1 1\n");
                Directory.CreateDirectory(tempExportDir);
                if (!string.IsNullOrEmpty(scnGame.instance?.levelPath))
                    File.WriteAllText(scnGame.instance.levelPath, editor.levelData.Encode());
                var getExport = AccessTools.Method(typeof(scnEditor), "GetExportLevelFiles",
                    new[] { typeof(string), typeof(bool).MakeByRefType(), typeof(DLCManager[]).MakeByRefType() });
                object[] invokeArgs = { tempExportDir, false, null };
                var files = getExport?.Invoke(editor, invokeArgs) as List<string>;
                bool hasNoisePkg = files != null && files.Any(f => f.EndsWith("NoiseField.event", StringComparison.OrdinalIgnoreCase));
                bool hasCgPkg = files != null && files.Any(f => f.EndsWith("ColorGrading.event", StringComparison.OrdinalIgnoreCase));
                bool hasLutSidecar = files != null && files.Any(f => f.EndsWith("v2_export_test.cube", StringComparison.OrdinalIgnoreCase));
                bool noVirtualCarrier = files != null && !files.Any(f => f.Replace('\\', '/').Contains("pev/"));
                bool encoded = editor.levelData.Encode().Contains("v2_export_test.cube");
                exportOk = lutSet && encoded && hasNoisePkg && hasCgPkg && hasLutSidecar && noVirtualCarrier;
                exportDetail = $"noisePkg={hasNoisePkg} cgPkg={hasCgPkg} set={lutSet}({lutReason}) encoded={encoded} lut={hasLutSidecar} noVirtual={noVirtualCarrier} count={files?.Count ?? -1}";
            }
            catch (Exception e) { exportDetail = (e.InnerException ?? e).Message; }
            finally
            {
                try { if (File.Exists(tempLutPath)) File.Delete(tempLutPath); } catch { }
                try { if (Directory.Exists(tempExportDir)) Directory.Delete(tempExportDir, true); } catch { }
            }
            Record(legacy ? "V2-LEGACY-CHART-EXPORT" : "V2-CHART-EXPORT-DISCOVERY", exportOk, exportDetail);

            // 11. Live playback with all 7 events + BlackHole + Video + NoiseFieldState + Rewind
            var bhType = EventRegistry.GetVirtualType("pev.black-hole");
            var vidType = EventRegistry.GetVirtualType("pev.video");
            var cwType = EventRegistry.GetVirtualType("pev.camera-warp");
            var ssType = EventRegistry.GetVirtualType("pev.screen-shake");
            var puType = EventRegistry.GetVirtualType("pev.pulse");
            var nfsType = EventRegistry.GetVirtualType("pev.noise-field-state");
            editor.AddEventAtSelected(bhType);
            editor.AddEventAtSelected(vidType);
            addEventMethod?.Invoke(editor, new object[] { 1, cwType });
            addEventMethod?.Invoke(editor, new object[] { 2, ssType });
            addEventMethod?.Invoke(editor, new object[] { 2, puType });
            addEventMethod?.Invoke(editor, new object[] { 2, nfsType });
            yield return null;

            string populatedPlayChart = Path.Combine(Path.GetDirectoryName(_chartPath), "v2_playmode_all.adofai");
            File.WriteAllText(populatedPlayChart, editor.levelData.Encode());

            bool playOk = true;
            string playErr = "ok";
            try { editor.Play(); }
            catch (Exception e) { playOk = false; playErr = e.Message; }
            yield return new WaitForSecondsRealtime(1.5f);

            // S1 live proof: ColorGrading's AfterPost CameraPass MUST still be registered after ApplyEventsToFloors + Play()!
            Record("V2-REFERENCED-PACKAGES-ONLY",
                ChartPackages.Active.Count == (legacy ? 8 : 7) && ChartPackages.Active.Count(p => p.NativeModule != null) == 4,
                "active=" + string.Join(",", ChartPackages.Active.Select(p => p.PackageId)));
            int cgPassesDuringPlay = PEV.Output.CameraPassHost.CountPassesForPackage("pev.color-grading");
            Record("V2-S1-COLORGRADING-PASS-SURVIVES-COMPILE",
                cgPassesDuringPlay >= 1,
                $"colorGradingPassesDuringPlay={cgPassesDuringPlay} totalActivePasses={PEV.Output.CameraPassHost.ActivePassCount}");

            // S2 live proof: FaultGuardedRuntime tripping MUST roll back GameSignalsHost subscriptions owned by that scope!
            int sigBefore = PEV.Bridge.GameSignalsHost.ActiveSubscriptionCount;
            bool sigCleaned = false;
            {
                string sigOwner = FaultGuardedModule.NextScopedOwner("test.live.sig", "rt");
                var probeRt = new FaultGuardedRuntime(sigOwner, new LiveSignalFaultProbe(sigOwner));
                int sigDuring = PEV.Bridge.GameSignalsHost.ActiveSubscriptionCount;
                probeRt.OnFrameUpdate(new PEV.Contracts.Lifecycle.FrameContext(0, 0, 0, 0.016f, 0.016f, 0, 120f, 1f, false));
                int sigAfterFault = PEV.Bridge.GameSignalsHost.ActiveSubscriptionCount;
                sigCleaned = probeRt.Faulted && sigDuring == sigBefore + 1 && sigAfterFault == sigBefore;
                probeRt.Dispose();
            }
            Record("V2-S2-SIGNALS-FAULT-ROLLBACK", sigCleaned, $"baseline={sigBefore} cleaned={sigCleaned}");
            BridgeProbes.Run(Record);

            try { editor.SwitchToEditMode(); }
            catch (Exception e) { playOk = false; playErr = "stop: " + e.Message; }
            yield return new WaitForSecondsRealtime(0.5f);

            Record("V2-ALL7-LIVE-PLAY-AND-REWIND", playOk, playErr);

            // No module on the main level can supply this native dependency.
            editor.OpenLevel(_chartPath);
            yield return WaitEditorReady(editor);
            VerifyNativeWorld(editor, populatedPlayChart, tempLutPath, legacy);
            yield return PasteProbes.Run(editor, _chartPath, Record);

            // 11b. Play-mode (#04) idle-package isolation: blank chart in scnGame must NOT activate/prompt unused .event files
            foreach (var rec in Plugin.Trust.TrustedRecords.ToList())
                Plugin.Trust.Revoke(rec.Sha256);

            GCS.customLevelPaths = new[] { _chartPath };
            GCS.customLevelIndex = 0;
            GCS.loadCustomFromBundle = false;
            // The host retires pending UI tweens in its scene transition. Direct Unity
            // loads bypass that teardown and leave callbacks targeting destroyed controls.
            ADOBase.loader.LoadSceneWithTransition(WipeDirection.StartsFromRight, "scnGame");
            {
                float t0 = Time.unscaledTime;
                while ((scnGame.instance == null || ADOBase.editor != null) && Time.unscaledTime - t0 < 20f)
                    yield return null;
                yield return new WaitForSecondsRealtime(0.8f);
                bool blankInPlay = scnGame.instance != null && ADOBase.editor == null;
                int blankPending = Plugin.Trust.Pending.Count;
                int blankActive = ChartPackages.Active.Count;
                Record("V2-PLAYMODE-IDLE-PKG-ISOLATED",
                    blankInPlay && blankPending == 0 && blankActive == 0,
                    $"inPlay={blankInPlay} pending={blankPending} active={blankActive}");
            }

            // 11c. Non-editor play-mode (scnGame) TrustGate block -> approve -> live reload test on populated chart
            bool playModeTrustOk = false;
            string playModeDetail = "";
            {
                GCS.customLevelPaths = new[] { populatedPlayChart };
                GCS.customLevelIndex = 0;
                GCS.loadCustomFromBundle = false;
                var previousGame = scnGame.instance;
                ADOBase.loader.LoadSceneWithTransition(WipeDirection.StartsFromRight, "scnGame");
                float t0 = Time.unscaledTime;
                while ((scnGame.instance == null || ReferenceEquals(scnGame.instance, previousGame) ||
                        ADOBase.editor != null) && Time.unscaledTime - t0 < 20f)
                    yield return null;
                yield return new WaitForSecondsRealtime(1.0f);

                bool inPlayScene = scnGame.instance != null && ADOBase.editor == null;
                int pendingInPlay = Plugin.Trust.Pending.Count;
                int nativeBeforeApprove = ChartPackages.Active.Count(p => p.NativeModule != null);

                foreach (var req in Plugin.Trust.Pending.ToList())
                    Plugin.Trust.ApprovePermanently(req);
                ChartPackages.ReloadCurrentChartAfterTrustChange();
                yield return new WaitForSecondsRealtime(1.2f);

                int nativeAfterApprove = ChartPackages.Active.Count(p => p.NativeModule != null);
                int cgPassesInScnGame = PEV.Output.CameraPassHost.CountPassesForPackage("pev.color-grading");
                playModeTrustOk = inPlayScene && pendingInPlay == 4 && nativeBeforeApprove == 0 && nativeAfterApprove == 4 && cgPassesInScnGame >= 1;
                playModeDetail = $"inPlay={inPlayScene} pending={pendingInPlay} nativeBefore={nativeBeforeApprove} nativeAfter={nativeAfterApprove} cgPasses={cgPassesInScnGame}";
            }
            Record("V2-PLAYMODE-SCNGAME-TRUST-RELOAD", playModeTrustOk, playModeDetail);
            try { if (File.Exists(populatedPlayChart)) File.Delete(populatedPlayChart); } catch { }

            // Test both sides of the old virtual integer threshold, through the real clipboard path.
            var clipboard = new Dictionary<string, LevelEvent>();
            foreach (var id in new[] { "pev.screen-shake", "pev.pulse" })
            {
                var source = scnGame.instance?.levelData?.levelEvents?.FirstOrDefault(e => e != null &&
                    !e.IsDecoration && LevelStorage.TryGetData(e, out var data) && data.Id == id && !data.IsPlaceholder);
                if (source != null) clipboard.Add(id, source.Copy());
            }

            // 12. Clean unload verification
            ChartPackages.Unload();
            LevelStorage.Clear();
            Record("V2-UNLOAD-CLEAN",
                ChartPackages.Active.Count == 0 && LevelStorage.AttachedCount == 0 && EventRegistry.All.Count == 0,
                $"activePkgs={ChartPackages.Active.Count} attached={LevelStorage.AttachedCount} reg={EventRegistry.All.Count}");

            var checks = new List<string>();
            foreach (var pair in clipboard)
            {
                try
                {
                    var pasted = pair.Value.CopyShallow();
                    bool ok = pasted?.eventType == LevelEventType.EditorComment &&
                        (pasted.GetString("comment") ?? "").StartsWith("@PEV2 ", StringComparison.Ordinal) &&
                        LevelStorage.TryGetData(pasted, out var data) && data.IsPlaceholder && data.Id == pair.Key;
                    checks.Add($"{pair.Key}:{(int)pair.Value.eventType}={ok}");
                }
                catch (Exception e) { checks.Add(pair.Key + ": " + e.Message); }
            }
            LevelStorage.Clear();
            Record("V2-A12-LIVE-HARMONY-COPYSHALLOW", checks.Count == 2 && checks.All(x => x.EndsWith("=True")),
                string.Join(", ", checks));

            try { if (File.Exists(savedPath)) File.Delete(savedPath); } catch { }
            FinishAndQuit();
        }

        private void VerifyNativeWorld(scnEditor editor, string source, string asset, bool legacy)
        {
            string id = legacy ? "V2-LEGACY-SUBLEVEL-EXPLICIT" : "V2-SUBLEVEL-NATIVE-EXPORT";
            string sub = Path.ChangeExtension(_chartPath, null) + "1.adofai";
            string stage = Path.Combine(Path.GetDirectoryName(source), Guid.NewGuid().ToString("N"));
            if (File.Exists(sub) || File.Exists(asset)) { Record(id, false, "fixture collision"); return; }
            try
            {
                File.Copy(source, sub);
                File.WriteAllText(asset, "external LUT");
                Directory.CreateDirectory(stage);
                bool empty = ChartPackages.Active.Count == 0;
                var getExport = AccessTools.Method(typeof(scnEditor), "GetExportLevelFiles",
                    new[] { typeof(string), typeof(bool).MakeByRefType(), typeof(DLCManager[]).MakeByRefType() });
                var files = (List<string>)getExport.Invoke(editor, new object[] { stage, false, null });
                bool found = files.Any(f => Path.GetFileName(f) == "ColorGrading.event") &&
                    files.Any(f => Path.GetFileName(f) == "sub1.adofai" && File.ReadAllText(f) == File.ReadAllText(sub)) &&
                    files.Any(f => Path.GetFileName(f) == Path.GetFileName(asset) && File.ReadAllText(f) == "external LUT");
                Record(id, empty && found && ChartPackages.Active.Count == 0,
                    $"idleMain={empty} subAndLut={found} liveAfter={ChartPackages.Active.Count} files={files.Count}");
            }
            catch (Exception e) { Record(id, false, (e.InnerException ?? e).Message); }
            finally
            {
                File.Delete(sub);
                File.Delete(asset);
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
            }
        }

        private sealed class LiveSignalFaultProbe : PEV.Contracts.Lifecycle.IEventRuntime
        {
            internal LiveSignalFaultProbe(string ownerId)
            {
                PEV.Bridge.GameSignalsHost.Instance.Subscribe(ownerId, PEV.Contracts.Game.GameSignalKind.Hit, _ => { });
            }
            public void OnCompileChart(PEV.Contracts.Game.IChartCompiler compiler, IReadOnlyList<PEV.Contracts.Storage.IParamSnapshot> instances) { }
            public void OnSessionStart(IReadOnlyList<PEV.Contracts.Storage.IParamSnapshot> instances) { }
            public void OnTrigger(PEV.Contracts.Storage.IParamSnapshot instance, PEV.Contracts.Lifecycle.TriggerContext ctx) { }
            public void OnFrameUpdate(PEV.Contracts.Lifecycle.FrameContext ctx) => throw new InvalidOperationException("live S2 fault probe");
            public void OnLateUpdate(PEV.Contracts.Lifecycle.FrameContext ctx) { }
            public void OnPauseChanged(bool paused) { }
            public void OnRewind(PEV.Contracts.Lifecycle.RewindContext ctx) { }
            public void Dispose() { }
        }

        private sealed class ProbeUguiWidget : IInspectorWidget
        {
            internal RectTransform MountedContainer;
            public void OnSelectionChanged(IReadOnlyList<PEV.Contracts.Storage.IParamMutation> selection) { }
            public void OnTransactionApplied(EditorTransactionKind kind) { }
            public void OnDrawOverlayGui(Rect safeArea) { }
            public void MountUnityUi(RectTransform hostContainer)
            {
                MountedContainer = hostContainer;
                var child = new GameObject("ProbeChild", typeof(RectTransform));
                child.transform.SetParent(hostContainer, worldPositionStays: false);
            }
            public void Dispose() { }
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
            try { System.Diagnostics.Process.GetCurrentProcess().Kill(); }
            catch { Environment.Exit(fail == 0 ? 0 : 1); }
        }
    }
}
#endif
