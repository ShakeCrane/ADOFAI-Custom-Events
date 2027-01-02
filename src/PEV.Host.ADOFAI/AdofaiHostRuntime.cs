using System;
using PEV.Bridge;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Core;
using PEV.Output;

namespace PEV.Host.ADOFAI
{
    /// <summary>
    /// Adapter that exposes the seven historical PEV.Bridge / PEV.Output singletons through
    /// Core's internal <see cref="IHostRuntime"/> seam. Behavior and ordering are unchanged.
    /// </summary>
    internal sealed class AdofaiHostRuntime : IHostRuntime
    {
        private readonly IGameBridge _game = GameBridgeImpl.Instance;
        private readonly IDecorationVisualHost _decorationVisuals = DecorationVisualHostImpl.Instance;
        private readonly ICameraPassHost _cameraPasses = CameraPassHost.Instance;
        private readonly ICameraArbitrator _cameraArbitrator = CameraArbitratorHost.Instance;
        private readonly IAudioHost _audio = AudioHostImpl.Instance;
        private readonly IOverlayHost _overlays = OverlayHostImpl.Instance;
        private readonly IControlArbitrator _controls = GameControlArbitratorHost.Instance;

        public IGameBridge Game => _game;
        public string HostGameVersion
        {
            get
            {
                try { return UnityEngine.Application.version ?? "unknown"; }
                catch { return "unknown"; }
            }
        }
        public IDecorationVisualHost DecorationVisuals => _decorationVisuals;
        public ICameraPassHost CameraPasses => _cameraPasses;
        public ICameraArbitrator CameraArbitrator => _cameraArbitrator;
        public IAudioHost Audio => _audio;
        public IOverlayHost Overlays => _overlays;
        public IControlArbitrator Controls => _controls;
        public PEV.Contracts.Editor.IEditorHost Editor => PEV.Editor.EditorHostImpl.Instance;

        public void ClearOwner(string ownerId)
        {
            // Same order and empty-catch isolation as ResourceScopeRegistry.CleanupOwner.
            try { GameControlArbitratorHost.Instance.ClearOwner(ownerId); } catch { }
            try { GameSignalsHost.ClearOwner(ownerId); } catch { }
            try { GameJudgmentHost.ClearOwner(ownerId); } catch { }
            try { CameraArbitratorHost.ClearOwner(ownerId); } catch { }
            try { CameraPassHost.ClearOwner(ownerId); } catch { }
            try { AudioHostImpl.ClearOwner(ownerId); } catch { }
            try { OverlayHostImpl.ClearOwner(ownerId); } catch { }
        }

        public void ClearAll()
        {
            // Same order and per-step isolation/logging as ChartPackages.ResetSession's Safe calls.
            Safe(CameraPassHost.ClearAll);
            Safe(CameraArbitratorHost.ClearAll);
            Safe(AudioHostImpl.ClearAll);
            Safe(OverlayHostImpl.ClearAll);
            Safe(GameControlArbitratorHost.ClearAll);
            Safe(GameSignalsHost.ClearAll);
            Safe(GameJudgmentHost.ClearAll);
        }

        public void RewindOwner(string ownerId)
        {
            // Same order as RuntimeHost.NotifyRewind; exceptions are not swallowed there.
            AudioHostImpl.OnRewindOwner(ownerId);
            CameraArbitratorHost.ClearOwner(ownerId);
            GameControlArbitratorHost.Instance.ClearOwner(ownerId);
        }

        public void ClearOverlayOwner(string ownerId) => OverlayHostImpl.ClearOwner(ownerId);

        public void SetOrReplaceControlOverride(string ownerId, string key, object value, int priority) =>
            GameControlArbitratorHost.Instance.SetOrReplaceOverride(ownerId, key, value, priority);

        public void ReportReset() => PEV.Editor.EditorReport.Reset();
        public void ReportAdd(string kind, string detail) => PEV.Editor.EditorReport.Add(kind, detail);
        public void ReportAddFrom(PEV.Storage.RestoreSummary summary) => PEV.Editor.EditorReport.AddFrom(summary);
        public void ReportSchedule() => PEV.Editor.EditorReport.Schedule();
        public System.Collections.Generic.IEnumerable<string> ReportDetails() => PEV.Editor.EditorReport.Details();
        public void ReportShowIfNeeded() => PEV.Editor.EditorReport.ShowIfNeeded();
        public void PalettePublishCurrentEditor()
        {
            if (global::ADOBase.editor != null) PEV.Editor.ChartEventPalette.Publish(global::ADOBase.editor);
        }
        public void PaletteClearCurrentEditor()
        {
            if (global::ADOBase.editor != null) PEV.Editor.ChartEventPalette.Clear(global::ADOBase.editor);
        }
        public void InspectorSlotClear() => PEV.Editor.InspectorSlotHost.Clear();
        public void InspectorSlotRebuild() => PEV.Editor.InspectorSlotHost.RebuildFromActivePackages();
        public void PreviewMarkDirty(PEV.Contracts.Storage.EventUid? uid) => PEV.Editor.EditorPreviewHost.MarkDirty(uid);
        public void PreviewClear() => PEV.Editor.EditorPreviewHost.Clear();
        public void PreviewRebuild() => PEV.Editor.EditorPreviewHost.RebuildFromActivePackages();
        public void PreviewSuspendScripts() => PEV.Editor.EditorPreviewHost.SuspendScriptsForPlaytest();
        public void ObjectHostInstall() => PEV.Objects.ObjectHost.Install();
        public void ObjectHostOpen(object level, string directory, object editor) =>
            PEV.Objects.ObjectHost.Open(level as global::ADOFAI.LevelData, directory, editor as global::scnEditor);
        public void ObjectHostClose() => PEV.Objects.ObjectHost.Close();
        public void EnumLabelsClearChart() => PEV.Registry.EnumLabels.ClearChart();
        public void EnumLabelsRegister(PEV.Model.ParamSpec spec, global::System.Action<string> log) =>
            PEV.Registry.EnumLabels.Register(spec, log);
        public PEV.Contracts.Packages.IPackageContext CreatePackageContext(PEV.Model.EventManifest manifest, string directory) =>
            new PEV.Loading.PackageContextImpl(manifest, directory);
        public bool ExportManifestHasExtension(object level) =>
            PEV.Editor.ExportManifest.HasExtension(level as global::ADOFAI.LevelData);
        public void WriteChartAtomic(string path, string text) => PEV.Loading.ChartSave.WriteAtomic(path, text);
        public bool EditorHasUnsavedChanges(object editor) =>
            PEV.Editor.EditorHostImpl.HasUnsavedChanges(editor as global::scnEditor);
        public bool EditorIsPlayMode(object editor) =>
            PEV.Editor.EditorHostImpl.IsEditorPlayMode(editor as global::scnEditor);
        public bool EditorIsEditing(object editor) =>
            PEV.Editor.EditorHostImpl.IsEditing(editor as global::scnEditor);
        public bool EditorCanPlace(object editor, PEV.Model.EventManifest manifest, int floor) =>
            PEV.Editor.EditorHostImpl.CanPlace(editor as global::scnEditor, manifest, floor);
        public PEV.Contracts.Storage.EventUid? EditorPlace(object editor, PEV.Model.EventManifest manifest,
            int? floor, System.Collections.Generic.IReadOnlyDictionary<string, object> initialParams) =>
            PEV.Editor.EditorHostImpl.Place(editor as global::scnEditor, manifest, floor, initialParams);

        public bool IsGameplayActive() => GameBridgeImpl.IsGameplayActive(ADOBase.controller);

        public void EnsureCameraPassRunners() => CameraPassHost.EnsureRunners();

        public void SyncActiveFrame() => GameControlArbitratorHost.SyncActiveFrame();

        public IChartCompilerBatch BeginChartCompilerBatch(IChartCompiler compiler) =>
            (compiler as ChartCompilerHost)?.BeginBatch();

        private static void Safe(Action action)
        {
            try { action(); }
            catch (Exception e)
            {
                try { Plugin.Log($"chart operation {action.Method.Name} failed: {e.GetType().Name}"); } catch { }
            }
        }
    }
}
