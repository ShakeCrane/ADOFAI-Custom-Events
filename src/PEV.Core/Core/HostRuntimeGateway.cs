using System;
using System.Reflection;
using System.Threading;
using PEV.Contracts.Arbitration;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;

namespace PEV.Core
{
    /// <summary>
    /// Core's only view of the game-facing host runtime. PEV.Host.ADOFAI implements this and
    /// installs it through its public bootstrap before CoreServices or any Core seam is used.
    /// </summary>
    internal interface IHostRuntime
    {
        string HostGameVersion { get; }
        IGameBridge Game { get; }
        IDecorationVisualHost DecorationVisuals { get; }
        ICameraPassHost CameraPasses { get; }
        ICameraArbitrator CameraArbitrator { get; }
        IAudioHost Audio { get; }
        IOverlayHost Overlays { get; }
        IControlArbitrator Controls { get; }
        IEditorHost Editor { get; }

        /// <summary>Revokes one owner from every service in the historical order; each step is isolated.</summary>
        void ClearOwner(string ownerId);
        /// <summary>Clears every service in the historical order; each step is isolated.</summary>
        void ClearAll();
        /// <summary>Rewinds audio, camera and controls for one owner in the historical order.</summary>
        void RewindOwner(string ownerId);
        void ClearOverlayOwner(string ownerId);
        void SetOrReplaceControlOverride(string ownerId, string key, object value, int priority);
        void ReportReset();
        void ReportAdd(string kind, string detail);
        void ReportAddFrom(PEV.Storage.RestoreSummary summary);
        void ReportSchedule();
        System.Collections.Generic.IEnumerable<string> ReportDetails();
        void ReportShowIfNeeded();
        void PalettePublishCurrentEditor();
        void PaletteClearCurrentEditor();
        void InspectorSlotClear();
        void InspectorSlotRebuild();
        void PreviewMarkDirty(PEV.Contracts.Storage.EventUid? uid);
        void PreviewClear();
        void PreviewRebuild();
        void PreviewSuspendScripts();
        void ObjectHostInstall();
        void ObjectHostOpen(object level, string directory, object editor);
        void ObjectHostClose();
        void EnumLabelsClearChart();
        void EnumLabelsRegister(PEV.Model.ParamSpec spec, Action<string> log);
        PEV.Contracts.Packages.IPackageContext CreatePackageContext(PEV.Model.EventManifest manifest, string directory);
        bool ExportManifestHasExtension(object level);
        void WriteChartAtomic(string path, string text);
        bool EditorHasUnsavedChanges(object editor);
        bool EditorIsPlayMode(object editor);
        bool EditorIsEditing(object editor);
        bool EditorCanPlace(object editor, PEV.Model.EventManifest manifest, int floor);
        PEV.Contracts.Storage.EventUid? EditorPlace(object editor, PEV.Model.EventManifest manifest,
            int? floor, System.Collections.Generic.IReadOnlyDictionary<string, object> initialParams);
        bool IsGameplayActive();
        void EnsureCameraPassRunners();
        void SyncActiveFrame();
        /// <summary>Returns null when the compiler is not a Host chart compiler; the caller keeps using it directly.</summary>
        IChartCompilerBatch BeginChartCompilerBatch(IChartCompiler compiler);
    }

    /// <summary>
    /// Transactional chart-compiler slice owned by Core. ChartCompilerHost in PEV.Host.ADOFAI
    /// implements it and exposes it through <see cref="IHostRuntime.BeginChartCompilerBatch"/>.
    /// </summary>
    internal interface IChartCompilerBatch : IChartCompiler, IDisposable
    {
        bool Rejected { get; }
        void Reject();
        void Commit();
    }

    /// <summary>Single Core-owned slot for the Host runtime and its loaded assembly.</summary>
    internal static class HostRuntimeGateway
    {
        private static readonly object Gate = new object();
        private static IHostRuntime _runtime;
        private static Assembly _hostAssembly;

        internal static IHostRuntime Runtime
        {
            get
            {
                var runtime = Volatile.Read(ref _runtime);
                if (runtime == null)
                    throw new InvalidOperationException(
                        "PEV host runtime is not installed. Load PEV.Core through Plugin.Load or call HostBootstrap.InstallServices before using CoreServices.");
                return runtime;
            }
        }

        internal static IHostRuntime Current => Volatile.Read(ref _runtime);
        internal static bool IsInstalled => Volatile.Read(ref _runtime) != null;
        internal static Assembly HostAssembly => Volatile.Read(ref _hostAssembly);

        internal static void Install(IHostRuntime runtime, Assembly hostAssembly)
        {
            if (runtime == null) throw new ArgumentNullException(nameof(runtime));
            if (hostAssembly == null) throw new ArgumentNullException(nameof(hostAssembly));
            lock (Gate)
            {
                if (_runtime != null && !ReferenceEquals(_runtime, runtime))
                    throw new InvalidOperationException("PEV host runtime is already installed.");
                Volatile.Write(ref _hostAssembly, hostAssembly);
                Volatile.Write(ref _runtime, runtime);
            }
        }

        internal static void Clear()
        {
            lock (Gate)
            {
                Volatile.Write(ref _runtime, null);
                Volatile.Write(ref _hostAssembly, null);
            }
        }
    }
}
