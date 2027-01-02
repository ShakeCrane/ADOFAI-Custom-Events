using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using ADOFAI;
using Newtonsoft.Json.Linq;
using PEV.Bridge;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Output;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;
using PEV.Core;
using PEV.Host.ADOFAI;
using PEV.Loading;
using PEV.Model;
using PEV.Output;
using PEV.Registry;
using PEV.Runtime;
using PEV.Storage;
using UnityEngine;

namespace PEV.Core.Tests
{
    /// <summary>
    /// Headless deterministic unit test suite for PEV.Core & PEV.Contracts.
    /// Runs without Unity runtime via AssemblyResolve against ADOFAI Managed DLLs.
    /// Covers S1-S12 regressions, data integrity, provider compatibility, migration,
    /// resource ownership isolation, security boundaries, and script budgets.
    /// </summary>
    internal static partial class Program
    {
        private static int _passed;
        private static int _failed;
        private static string _managedDir;
        private static FieldInfo _levelEventDataField;
        private static FieldInfo _levelEventDisabledField;
        private static FieldInfo _levelEventTypeField;
        private static FieldInfo _levelEventFloorField;
        private static FieldInfo _levelEventInfoField;

        private static int Main(string[] args)
        {
            string gameDir = Environment.GetEnvironmentVariable("ADOFAI_GAME_DIR");
            if (string.IsNullOrEmpty(gameDir))
                gameDir = @"D:\Program Files (x86)\Steam\steamapps\common\A Dance of Fire and Ice";
            _managedDir = Path.Combine(gameDir, "A Dance of Fire and Ice_Data", "Managed");

            AppDomain.CurrentDomain.AssemblyResolve += ResolveGameAssembly;

            // CoreServices now forwards to the host installed from PEV.Host.ADOFAI.
            // Install its seven services (no Harmony patch pass) before any CoreServices use.
            if (!HostBootstrap.InstallServices(Console.WriteLine))
            {
                Console.WriteLine("FATAL: PEV.Host.ADOFAI services failed to install");
                return 2;
            }

            RunSuite();
            RunRegressionProbes();
            RunObjectTests();
            RunStorageRoundTripTests();
            RunV3CarrierTests();
            RunNativeFamilyParamTests();
            RunRuntimeLtsTests();
            RunResourceBudgetTests();
            Test("Editor_RegistrationAndPlacement", Test_EditorRegistrationAndPlacement);
            RunBridgeRegressionTests();
            RunExportTests();
            RunLoadingTests();

            Console.WriteLine();
            Console.WriteLine($"HEADLESS SUMMARY pass={_passed} fail={_failed} total={_passed + _failed}");
            return _failed == 0 ? 0 : 1;
        }

        private static Assembly ResolveGameAssembly(object sender, ResolveEventArgs args)
        {
            string simple = new AssemblyName(args.Name).Name + ".dll";
            string p1 = Path.Combine(_managedDir, simple);
            if (File.Exists(p1)) return Assembly.LoadFrom(p1);
            string p2 = Path.Combine(_managedDir, "UnityModManager", simple);
            if (File.Exists(p2)) return Assembly.LoadFrom(p2);
            return null;
        }

        private static void InitReflection()
        {
            Plugin.Verbose = false;
            if (_levelEventDataField != null) return;
            const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            _levelEventDataField = typeof(LevelEvent).GetField("data", bf);
            _levelEventDisabledField = typeof(LevelEvent).GetField("disabled", bf);
            _levelEventTypeField = typeof(LevelEvent).GetField("eventType", bf);
            _levelEventFloorField = typeof(LevelEvent).GetField("floor", bf);
            _levelEventInfoField = typeof(LevelEvent).GetField("info", bf);

            if (GCS.levelEventsInfo == null)
                GCS.levelEventsInfo = new Dictionary<string, LevelEventInfo>();
            if (GCS.levelEventTypeString == null)
                GCS.levelEventTypeString = new Dictionary<LevelEventType, string>();
            if (!GCS.levelEventsInfo.ContainsKey("EditorComment"))
            {
                var info = (LevelEventInfo)FormatterServices.GetUninitializedObject(typeof(LevelEventInfo));
                info.name = "EditorComment";
                info.type = LevelEventType.EditorComment;
                info.propertiesInfo = new Dictionary<string, ADOFAI.PropertyInfo>
                {
                    ["comment"] = MakeProp("comment", PropertyType.String, "")
                };
                GCS.levelEventsInfo["EditorComment"] = info;
                GCS.levelEventTypeString[LevelEventType.EditorComment] = "EditorComment";
            }
        }

        private static ADOFAI.PropertyInfo MakeProp(string name, PropertyType type, object def)
        {
            var p = (ADOFAI.PropertyInfo)FormatterServices.GetUninitializedObject(typeof(ADOFAI.PropertyInfo));
            p.name = name;
            p.type = type;
            p.value_default = def;
            return p;
        }

        private static void Test(string name, Action body)
        {
            InitReflection();
            ResetCoreState();
            try
            {
                body();
                _passed++;
                Console.WriteLine($"PASS  {name}");
            }
            catch (Exception e)
            {
                _failed++;
                Console.WriteLine($"FAIL  {name}: {e}");
            }
            finally
            {
                ResetCoreState();
            }
        }

        private static void Assert(bool cond, string message)
        {
            if (!cond) throw new Exception(message);
        }

        private static void ResetCoreState()
        {
            try { LevelStorage.Clear(); } catch { }
            try { EventRegistry.ClearChart(); } catch { }
            try { ChartPackages.Unload(); } catch { }
            try { CameraPassHost.ClearAll(); } catch { }
            try { GameSignalsHost.ClearAll(); } catch { }
            try { GameControlArbitratorHost.ClearAll(); } catch { }
            try { GameJudgmentHost.ClearAll(); } catch { }
            try { ResourceScopeRegistry.ClearAll(); } catch { }
        }

        private static void Test_HostRuntimeGateway()
        {
            var core = CoreServices.Instance;
            var services = new object[]
            {
                core.Game, core.DecorationVisuals, core.CameraPasses, core.CameraArbitrator,
                core.Audio, core.Overlays, core.Controls
            };
            foreach (var service in services)
                Assert(service != null && service.GetType().Assembly.GetName().Name == "PEV.Host.ADOFAI",
                    "service is not implemented by PEV.Host.ADOFAI: " +
                    (service == null ? "null" : service.GetType().FullName));
            Assert(!typeof(CoreServices).Assembly.GetReferencedAssemblies()
                    .Any(r => r.Name == "PEV.Host.ADOFAI"),
                "PEV.Core must not reference PEV.Host.ADOFAI at compile time");
            foreach (var name in new[]
                     {
                         "PEV.Bridge.GameBridgeImpl", "PEV.Output.AudioHostImpl", "PEV.Bridge.ChartCompilerHost",
                         "PEV.Bridge.GameSignalsHost", "PEV.Bridge.GameJudgmentHost",
                         "PEV.Bridge.GameControlArbitratorHost", "PEV.Output.CameraPassHost",
                         "PEV.Output.CameraArbitratorHost", "PEV.Output.OverlayHostImpl",
                         "PEV.Output.DecorationVisualHostImpl"
                     })
                Assert(typeof(CoreServices).Assembly.GetType(name) == null, "moved type still in PEV.Core: " + name);
            Assert(HostBootstrap.InstallServices(), "idempotent service reinstall failed");
            Assert(ReferenceEquals(core.Game, services[0]) && ReferenceEquals(core.Controls, services[6]),
                "service reinstall replaced the live host services");

            // Exercise Core's reflection-only bridge (the same path Plugin.Load uses) without
            // applying any Harmony patches.
            string hostDirectory = Path.GetDirectoryName(typeof(HostBootstrap).Assembly.Location);
            var load = typeof(Plugin).GetMethod("LoadHostAssembly", BindingFlags.NonPublic | BindingFlags.Static);
            Assert(load != null, "Plugin.LoadHostAssembly is missing");
            var loaded = (Assembly)load.Invoke(null, new object[] { hostDirectory });
            Assert(ReferenceEquals(loaded, typeof(HostBootstrap).Assembly),
                "explicit LoadFrom did not return the installed Host assembly");
            var install = typeof(Plugin).GetMethod("InstallHost", BindingFlags.NonPublic | BindingFlags.Static);
            Assert(install != null, "Plugin.InstallHost is missing");
            install.Invoke(null, new object[] { loaded, hostDirectory });
            Assert(ReferenceEquals(core.Game, services[0]), "reflection install replaced the live host services");
        }

        private static void RunSuite()
        {
            Test("Host_GatewayForwardsToHostAssembly_AndCoreHasNoHostReference", Test_HostRuntimeGateway);
            Test("S1_CompileRuntime_DoesNotClearMainRuntimeResources", Test_S1_CompileRuntimeIsolation);
            Test("S1_EditorPreview_ScopedIsolation_And_ModuleDisposeSweep", Test_S1_EditorPreviewAndModuleSweep);
            Test("S2_Signals_OwnerCleanup_OnFaultAndDispose", Test_S2_SignalsOwnerCleanup);
            Test("S3_PackageMigrator_TriggersOnSameTypeVersionRename", Test_S3_PackageMigratorSameTypeRename);
            Test("S3_IncompatibleTypes_Vector2AndChoice_PreservedAsPlaceholder", Test_S3_IncompatibleVector2AndChoice);
            Test("S4_PlaceholderCopy_WritesUniqueUidAndPreservesOriginalMetadata", Test_S4_PlaceholderCopyUidAndMetadata);
            Test("S4_EnsureUniqueIdentities_PreservesOriginalWhenClonePrecedesOriginal", Test_S4_EnsureUniqueIdentitiesOrder);
            Test("S6_JudgmentHost_ReentrancyGuard_PreventsDoubleFire", Test_S6_JudgmentReentrancy);
            Test("S7_TrustGate_RollsBackInMemoryApprovalOnSaveFailure", Test_S7_TrustGateSaveRollback);
            Test("S10_RewindContext_PreservesDistinctReasons", Test_S10_RewindReasons);
            Test("S11_EventLoader_RejectsDuplicateEntriesTraversalAndNestedJunction", Test_S11_EventLoaderSecurity);
            Test("S11_ScriptSandbox_SetControl_EnforcesDepthAndBoundedStack", Test_S11_ScriptSandboxControlSecurity);
            Test("S11_OptionalHooksFault_DoNotTripModule", Test_S11_OptionalHooksNonFatal);
            Test("S12_ZeroParamManifest_RejectsUndeclaredKey_And_SnapshotReaderTypes", Test_S12_ZeroParamAndSnapshotReader);
            Test("Core_ChartDependencies_PreservesOpaqueRootAndExtraFields", Test_Core_OpaqueRootAndExtraFields);
            Test("Core_DecorationManifest_RejectsReservedCarrierFieldNames", Test_Core_ReservedCarrierFields);
            Test("Core_LevelStorage_Bake_PreservesSameFloorOrderAndRefusesSilentDrop", Test_Core_BakeOrderAndNoSilentDrop);
            Test("Core_ChangeOfProvider_DoesNotOverwriteSameTypeLegacyValues", Test_Core_ChangeOfProviderPreservation);
            Test("Core_EventInstanceData_DepthLimitAndNaNRejection", Test_Core_DepthLimitAndNaN);

            // Round-3 Independent Audit Regression Probes (A1-A14 + F21/F34)
            Test("A1_ClipboardPaste_CrossChartProviderMismatchStaysPlaceholder", Test_A1_ClipboardProviderMismatch);
            Test("A2_TrustedUpgrade_DifferentShaWithMatchingMigratorSucceeds", Test_A2_MigrateAfterTrustedDllUpgrade);
            Test("A3_ZeroEdit_OutOfRangeInt_PreservedLosslessly", Test_A3_OutOfRangeIntPreserved);
            Test("A4_StaleMutationHandle_RejectedAfterReconcileActiveIndex", Test_A4_StaleHandleAfterReconcile);
            Test("A5_RejectedMigration_LeavesOriginalV1PayloadUntouched", Test_A5_RejectedMigrationPreservesOriginal);
            Test("A6_SuccessfulMigration_PreservesUntouchedNestedJsonObject", Test_A6_MigrationPreservesNestedObject);
            Test("A7_Bake_MissingEncodedRowForLiveVirtualAction_Throws", Test_A7_BakeMissingEncodedRowThrows);
            Test("A8_JudgmentInterceptor_ThrowAfterWrite_RollsBackOverride", Test_A8_JudgmentThrowRollsBack);
            Test("A9_NullFactoryReturn_CleansRegisteredResourcesImmediately", Test_A9_NullFactoryCleansResources);
            Test("A10_InspectorWidgetFactory_ReceivesScopedResourceOwnerId", Test_A10_InspectorWidgetScopedOwner);
            Test("A11_ChartDependencies_Schema2PerPackageExtraFieldsRoundtrip", Test_A11_PerPackageExtraFieldsRoundtrip);
            Test("A12_CopyShallowPrefix_MissingProviderProducesPortableComment", Test_A12_MissingProviderCopyPrefix);
            Test("A13_JudgmentDegPatch_MatchesHostRadianSignAndUnits", Test_A13_AngularTimeDifference);
            Test("A14_Bake_RejectsBareVirtualNumericEventTypeAfterRegistryClear", Test_A14_BareVirtualNumericRejected);
            Test("F21_F34_ExtensionRegistry_FrozenCaps_And_ControlHandleIdentity", Test_F21_F34_ExtensionsAndControls);
        }

        // ------------------------------------------------------------------
        // S1: Compile-time temp runtime MUST NOT clear live main runtime
        // ------------------------------------------------------------------
        private static void Test_S1_CompileRuntimeIsolation()
        {
            const string pkgId = "com.test.s1";
            var inner = new DummyScopedModule(pkgId);
            var guarded = new FaultGuardedModule(pkgId, inner);

            string mainOwner = FaultGuardedModule.NextScopedOwner(pkgId, "rt");
            string compileOwner = FaultGuardedModule.NextScopedOwner(pkgId, "compile");

            var mainSession = new FakeSession { ResourceOwnerId = mainOwner, IsCompileOnly = false };
            var compileSession = new FakeSession { ResourceOwnerId = compileOwner, IsCompileOnly = true };

            var mainRt = guarded.CreateRuntime(mainSession);
            Assert(mainRt != null, "main runtime must be created");
            Assert(CameraPassHost.CountPassesForOwner(mainOwner) == 1, "main pass must be registered");
            Assert(GameSignalsHost.ActiveSubscriptionCount == 1, "main signal must be registered");

            using (var compileRt = guarded.CreateRuntime(compileSession))
            {
                Assert(compileRt != null, "compile runtime created for compiler module");
                Assert(CameraPassHost.CountPassesForOwner(compileOwner) == 1, "compile temp pass registered");
            }

            Assert(CameraPassHost.CountPassesForOwner(compileOwner) == 0, "compile pass must be cleaned on dispose");
            Assert(CameraPassHost.CountPassesForOwner(mainOwner) == 1, "S1 REGRESSION: compile dispose wiped main runtime pass!");
            Assert(GameSignalsHost.ActiveSubscriptionCount == 1, "S1 REGRESSION: compile dispose wiped main runtime signal!");
            Assert(GameControlArbitratorHost.Instance.TryGetEffective("test.key", out var val) && Convert.ToInt32(val) == 100,
                "S1 REGRESSION: compile dispose wiped main runtime control override!");

            mainRt.Dispose();
            Assert(CameraPassHost.CountPassesForOwner(mainOwner) == 0, "main pass must be cleaned after main dispose");
            Assert(GameSignalsHost.ActiveSubscriptionCount == 0, "main signal must be cleaned after main dispose");
            Assert(!GameControlArbitratorHost.Instance.TryGetEffective("test.key", out _), "main control must be cleaned");
        }

        private static void Test_S1_EditorPreviewAndModuleSweep()
        {
            const string pkgId = "com.test.s1preview";
            var inner = new DummyScopedModule(pkgId);
            var guarded = new FaultGuardedModule(pkgId, inner);

            string mainOwner = FaultGuardedModule.NextScopedOwner(pkgId, "rt");
            var mainRt = guarded.CreateRuntime(new FakeSession { ResourceOwnerId = mainOwner });
            var preview = guarded.CreateEditorPreview(new FakeEditorHost());
            Assert(mainRt != null && preview != null, "main and preview must exist");
            Assert(CameraPassHost.CountPassesForPackage(pkgId) == 2, "both main and preview passes must be registered");

            inner.ThrowOnEditorUpdate = true;
            preview.OnEditorUpdate(0.016f);
            Assert(CameraPassHost.CountPassesForOwner(mainOwner) == 1, "preview fault must not wipe main runtime pass");
            Assert(CameraPassHost.CountPassesForPackage(pkgId) == 1, "preview pass must be cleaned on fault");

            guarded.Dispose();
            Assert(CameraPassHost.CountPassesForPackage(pkgId) == 0, "module dispose must sweep all remaining passes");
            Assert(GameSignalsHost.ActiveSubscriptionCount == 0, "module dispose must sweep all remaining signals");
        }

        // ------------------------------------------------------------------
        // S2: GameSignalsHost owner cleanup on fault & dispose
        // ------------------------------------------------------------------
        private static void Test_S2_SignalsOwnerCleanup()
        {
            var modA = new FaultingSignalModule("com.test.sigA");
            var modB = new FaultingSignalModule("com.test.sigB");
            var gA = new FaultGuardedModule("com.test.sigA", modA);
            var gB = new FaultGuardedModule("com.test.sigB", modB);

            var rtA = gA.CreateRuntime(new FakeSession { ResourceOwnerId = FaultGuardedModule.NextScopedOwner("com.test.sigA", "rt") });
            var rtB = gB.CreateRuntime(new FakeSession { ResourceOwnerId = FaultGuardedModule.NextScopedOwner("com.test.sigB", "rt") });

            Assert(GameSignalsHost.ActiveSubscriptionCount == 2, "expected 2 active signal subscriptions");

            rtA.OnFrameUpdate(new FrameContext(0, 0, 0, 0.016f, 0.016f, 0, 120f, 1f, false));
            Assert(GameSignalsHost.ActiveSubscriptionCount == 1, "S2 REGRESSION: faulted runtime leaked signal subscription");

            GameSignalsHost.Emit(GameSignalKind.Hit, 1, null, 0.0);
            Assert(modA.SignalHits == 0, "faulted module must not receive signals");
            Assert(modB.SignalHits == 1, "healthy module must still receive signals");

            rtB.Dispose();
            Assert(GameSignalsHost.ActiveSubscriptionCount == 0, "disposed runtime must clean signal subscriptions");
        }

        // ------------------------------------------------------------------
        // S3: IPackageMigrator triggers on version change (same-type rename)
        // ------------------------------------------------------------------
        private static void Test_S3_PackageMigratorSameTypeRename()
        {
            const string pkgId = "com.test.mig";
            string manifestJson = @"{
              ""schema"": 2,
              ""packageId"": ""com.test.mig"",
              ""version"": ""2.0.0"",
              ""runtime"": { ""tier"": ""native"", ""assembly"": ""dummy.dll"", ""entryType"": ""Dummy"" },
              ""events"": [{
                ""id"": ""com.test.mig.ev"",
                ""kind"": ""action"",
                ""name"": { ""en"": ""Mig"" },
                ""params"": [
                  { ""name"": ""velocity"", ""type"": ""Int"", ""default"": 5 }
                ]
              }]
            }";
            var defs = EventManifest.ParsePackage(manifestJson, "mig.event", out string err);
            Assert(defs != null && defs.Count == 1, "manifest parse failed: " + err);
            var def = defs[0];
            RegisterEventOffline(def);

            // Inject active LoadedPackage with our mock IPackageMigrator
            var migrator = new RenameSpeedToVelocityMigrator();
            var activeListField = typeof(ChartPackages).GetField("ActivePackages", BindingFlags.Static | BindingFlags.NonPublic);
            var activeList = (List<ChartPackages.LoadedPackage>)activeListField.GetValue(null);
            activeList.Add(new ChartPackages.LoadedPackage
            {
                PackageId = pkgId,
                Primary = def,
                NativeModule = new FaultGuardedModule(pkgId, migrator)
            });

            var level = CreateMinimalLevelData();
            var commentEv = CreateCommentEvent(1, "@PEV2 {\"s\":2,\"v\":\"1.0.0\",\"pkg\":\"com.test.mig\",\"id\":\"com.test.mig.ev\",\"uid\":\"mig_u1\",\"p\":{\"speed\":99}}");
            level.levelEvents.Add(commentEv);

            var summary = LevelStorage.Restore(level);
            Assert(summary.Restored == 1, $"expected 1 restored action, got {summary.Restored} (placeholders={summary.Placeholders}, problems={string.Join("; ", summary.Problems)})");
            Assert(LevelStorage.TryGetData(level.levelEvents[0], out var data), "event mig_u1 must be attached");
            Assert(!data.IsPlaceholder, "migrated event must NOT be placeholder");
            Assert(data.Version == "2.0.0", $"expected migrated version 2.0.0, got {data.Version}");
            Assert(data.Raw.TryGetValue("velocity", out var vel) && Convert.ToInt32(vel) == 99,
                "S3 REGRESSION: migrator did not rename speed=99 to velocity=99");
            Assert(!data.Raw.ContainsKey("speed"), "old parameter key 'speed' should be migrated away");
        }

        private static void Test_S3_IncompatibleVector2AndChoice()
        {
            string manifestJson = @"{
              ""schema"": 2,
              ""packageId"": ""com.test.types"",
              ""version"": ""2.0.0"",
              ""runtime"": { ""tier"": ""script"", ""script"": ""main.js"" },
              ""events"": [{
                ""id"": ""com.test.types.ev"",
                ""kind"": ""action"",
                ""name"": { ""en"": ""Types"" },
                ""params"": [
                  { ""name"": ""pos"", ""type"": ""Vector2"", ""default"": [0, 0] },
                  { ""name"": ""mode"", ""type"": ""Choice"", ""default"": ""Fast"", ""options"": [""Fast"", ""Slow""] }
                ]
              }]
            }";
            var defs = EventManifest.ParsePackage(manifestJson, "types.event", out string err);
            Assert(defs != null && defs.Count == 1, "parse failed: " + err);
            RegisterEventOffline(defs[0]);

            var level = CreateMinimalLevelData();
            var badVec = CreateCommentEvent(1, "@PEV2 {\"s\":2,\"v\":\"1.0.0\",\"pkg\":\"com.test.types\",\"id\":\"com.test.types.ev\",\"uid\":\"u_vec\",\"p\":{\"pos\":\"not-a-vec\",\"mode\":\"Fast\"}}");
            var badChoice = CreateCommentEvent(2, "@PEV2 {\"s\":2,\"v\":\"1.0.0\",\"pkg\":\"com.test.types\",\"id\":\"com.test.types.ev\",\"uid\":\"u_choice\",\"p\":{\"pos\":[1,2],\"mode\":\"LegacyDeletedOption\"}}");
            level.levelEvents.Add(badVec);
            level.levelEvents.Add(badChoice);

            LevelStorage.Restore(level);
            Assert(LevelStorage.TryGetData(level.levelEvents[0], out var dVec) && dVec.IsPlaceholder,
                "invalid Vector2 without migrator must remain placeholder (no silent overwrite)");
            Assert(LevelStorage.TryGetData(level.levelEvents[1], out var dChoice) && dChoice.IsPlaceholder,
                "unknown Choice option without migrator must remain placeholder (no silent overwrite)");
        }

        // ------------------------------------------------------------------
        // S4: Placeholder copy writes NEW UID while preserving unknown fields
        // ------------------------------------------------------------------
        private static void Test_S4_PlaceholderCopyUidAndMetadata()
        {
            string raw = "@PEV2 {\"s\":2,\"v\":\"3.0.0\",\"pkg\":\"com.missing.pkg\",\"id\":\"com.missing.ev\",\"uid\":\"orig_uid\",\"futureKey\":\"keep-me\",\"p\":{\"x\":42}}";
            var orig = EventInstanceData.ParseComment(raw, out string err);
            Assert(orig != null && err == null, "parse failed: " + err);
            orig.IsPlaceholder = true;

            var clone = orig.Clone("copy_uid_999");
            clone.IsPlaceholder = true;

            string origOut = orig.ToComment();
            string copyOut = clone.ToComment();
            string copyPayload = clone.ToPayload();

            Assert(origOut.Contains("\"orig_uid\""), "original must retain orig_uid");
            Assert(copyOut.Contains("\"copy_uid_999\""), "S4 REGRESSION: copied placeholder ToComment lost new UID!");
            Assert(!copyOut.Contains("\"orig_uid\""), "S4 REGRESSION: copied placeholder still contains original UID!");
            Assert(copyOut.Contains("\"futureKey\"") && copyOut.Contains("\"keep-me\""),
                "copied placeholder must preserve unknown top-level metadata verbatim");
            Assert(copyPayload.Contains("\"copy_uid_999\"") && copyPayload.Contains("\"keep-me\""),
                "copied placeholder decoration payload must also carry new UID and metadata");
        }

        private static void Test_S4_EnsureUniqueIdentitiesOrder()
        {
            var level = CreateMinimalLevelData();
            var origEv = CreateCommentEvent(5, "");
            var cloneEv = CreateCommentEvent(1, "");

            var origData = new EventInstanceData { Id = "com.test.a", PackageId = "com.test", Uid = "fixed_orig_uid" };
            var cloneData = origData.Clone("fixed_orig_uid");
            cloneData.IsCopyPendingReUid = true;

            level.levelEvents.Add(cloneEv);
            level.levelEvents.Add(origEv);
            LevelStorage.Attach(cloneEv, cloneData);
            LevelStorage.Attach(origEv, origData);

            LevelStorage.EnsureUniqueIdentities(level);

            Assert(LevelStorage.TryGetData(origEv, out var origBound) && origBound.Uid == "fixed_orig_uid",
                $"original lost its UID! got={origBound?.Uid}");
            Assert(LevelStorage.TryGetData(cloneEv, out var cloneBound) && cloneBound.Uid != "fixed_orig_uid",
                $"clone must receive a fresh UID! got={cloneBound?.Uid}");
            Assert(!cloneBound.IsCopyPendingReUid, "pending re-uid flag should be cleared");
        }

        // ------------------------------------------------------------------
        // S6: Judgment reentrancy guard prevents double execution
        // ------------------------------------------------------------------
        private static void Test_S6_JudgmentReentrancy()
        {
            int calls = 0;
            bool observedApprox = true;
            using (GameJudgmentHost.Instance.Register("owner.test", req =>
            {
                calls++;
                observedApprox = req.IsAngleApproximation;
                HitMargin nested = HitMargin.VeryEarly;
                GameJudgmentHost.EvaluateWithReentrancyGuard(0.01, 120f, 1f, 1.0, isAngleApprox: true, ref nested);
                req.OverrideMargin = "Auto";
            }))
            {
                HitMargin res = HitMargin.TooEarly;
                GameJudgmentHost.EvaluateWithReentrancyGuard(0.02, 120f, 1f, 1.0, isAngleApprox: false, ref res);
                Assert(calls == 1, $"S6 REGRESSION: expected 1 judgment interception, got {calls}");
                Assert(!observedApprox, "outer call should report IsAngleApproximation=false");
                Assert(res == HitMargin.Auto, $"expected OverrideMargin=Auto, got {res}");
            }
        }

        // ------------------------------------------------------------------
        // S7: TrustGate rolls back in-memory trust when Save() fails
        // ------------------------------------------------------------------
        private static void Test_S7_TrustGateSaveRollback()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "pev-trust-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string unwritablePath = Path.Combine(tempDir, "trusted-modules.json");
                Directory.CreateDirectory(unwritablePath);

                var gate = new TrustGate();
                gate.Load(unwritablePath);
                var req = new TrustGate.PendingRequest
                {
                    Sha256 = new string('a', 64),
                    PackageId = "com.test.trust",
                    EventName = "TrustTest",
                    FileName = "TrustTest.event",
                    UsedByChart = true
                };

                bool ok = gate.ApprovePermanently(req);
                Assert(!ok, "ApprovePermanently must return false when disk write fails");
                Assert(!gate.IsTrusted(req.Sha256), "S7 REGRESSION: failed save left SHA trusted in memory!");
                Assert(!string.IsNullOrEmpty(gate.LastError), "LastError must be populated on save failure");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        // ------------------------------------------------------------------
        // S10: RewindContext distinguishes ExitPlayMode / Restart / CheckpointRewind
        // ------------------------------------------------------------------
        private static void Test_S10_RewindReasons()
        {
            var r1 = new RewindContext(0, false, RewindReason.ExitPlayMode);
            var r2 = new RewindContext(0, true, RewindReason.Restart);
            var r3 = new RewindContext(42, true, RewindReason.CheckpointRewind);
            Assert(r1.Reason == RewindReason.ExitPlayMode && !r1.IsRestart, "ExitPlayMode mismatch");
            Assert(r2.Reason == RewindReason.Restart && r2.IsRestart, "Restart mismatch");
            Assert(r3.Reason == RewindReason.CheckpointRewind && r3.TargetFloor == 42, "CheckpointRewind mismatch");
        }

        // ------------------------------------------------------------------
        // S11: EventLoader rejects duplicate zip entries, traversal & nested junctions
        // ------------------------------------------------------------------
        private static void Test_S11_EventLoaderSecurity()
        {
            string tmp = Path.Combine(Path.GetTempPath(), "pev-loader-sec-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                string dupZip = Path.Combine(tmp, "dup.event");
                using (var z = ZipFile.Open(dupZip, ZipArchiveMode.Create))
                {
                    using (var w = new StreamWriter(z.CreateEntry("manifest.json").Open())) w.Write("{}");
                    using (var w = new StreamWriter(z.CreateEntry("manifest.json").Open())) w.Write("{}");
                }
                var rDup = new LoadReport();
                EventLoader.AddFromPath(dupZip, rDup);
                Assert(rDup.Packages.Count == 0 && rDup.Errors.Any(e => e.Contains("duplicate")),
                    "duplicate zip entry must be rejected");

                string travZip = Path.Combine(tmp, "trav.event");
                using (var z = ZipFile.Open(travZip, ZipArchiveMode.Create))
                {
                    using (var w = new StreamWriter(z.CreateEntry("manifest.json").Open()))
                        w.Write("{\"schema\":2,\"packageId\":\"com.t\",\"version\":\"1.0.0\",\"runtime\":{\"tier\":\"script\",\"script\":\"../evil.js\"},\"events\":[{\"id\":\"com.t.e\",\"kind\":\"action\",\"name\":{\"en\":\"E\"},\"params\":[]}]}");
                }
                var rTrav = new LoadReport();
                EventLoader.AddFromPath(travZip, rTrav);
                Assert(rTrav.Packages.Count == 0 && rTrav.Errors.Any(e => e.Contains("../evil.js")),
                    "path traversal entry must be rejected by script resource check: " + string.Join("; ", rTrav.Errors));

                string dirPkg = Path.Combine(tmp, "dirpkg.event");
                string outsideDir = Path.Combine(tmp, "outside");
                Directory.CreateDirectory(dirPkg);
                Directory.CreateDirectory(outsideDir);
                File.WriteAllText(Path.Combine(dirPkg, "manifest.json"), "{}");
                string junctionPath = Path.Combine(dirPkg, "linked");
                var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionPath}\" \"{outsideDir}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var proc = Process.Start(psi)) proc.WaitForExit(5000);
                if (Directory.Exists(junctionPath) && (File.GetAttributes(junctionPath) & FileAttributes.ReparsePoint) != 0)
                {
                    var rJunc = new LoadReport();
                    EventLoader.AddFromPath(dirPkg, rJunc);
                    Assert(rJunc.Packages.Count == 0 && rJunc.Errors.Any(e => e.Contains("symbolic link")),
                        "S11 REGRESSION: nested directory reparse point was not rejected!");
                }
            }
            finally
            {
                string jp = Path.Combine(tmp, "dirpkg.event", "linked");
                try { if (Directory.Exists(jp)) Directory.Delete(jp, false); } catch { }
                try { Directory.Delete(tmp, true); } catch { }
            }
        }

        // ------------------------------------------------------------------
        // S11: ScriptSandbox setControl depth guard + bounded control stack
        // ------------------------------------------------------------------
        private static void Test_S11_ScriptSandboxControlSecurity()
        {
            var fakePkg = new FakePackageContext("com.test.sb");
            string deepExpr = new string('[', 40) + "1" + new string(']', 40);
            string js = @"
                var n = 0;
                function onUpdate(ctx) {
                    n++;
                    pev.controls.set('s11.counter', n, 1);
                    pev.controls.set('s11.deep', " + deepExpr + @", 1);
                }";
            using (var sb = new ScriptSandbox("com.test.sb", js, fakePkg, CoreServices.Instance))
            {
                var fctx = new FrameContext(0.1, 1.0, 0.2, 0.016f, 0.016f, 0, 120f, 1f, false);
                for (int i = 0; i < 120; i++) sb.OnFrameUpdate(fctx);

                Assert(!sb.IsFaulted, "valid bounded script must not fault: " + fakePkg.LogErrors);
                Assert(GameControlArbitratorHost.Instance.TryGetEffective("s11.counter", out var val) && Convert.ToInt32(val) == 120,
                    "counter should equal 120");
                Assert(!GameControlArbitratorHost.Instance.TryGetEffective("s11.deep", out _),
                    "S11 REGRESSION: deeply nested JSON bypassed setControl depth limit!");

                var entriesField = typeof(GameControlArbitratorHost).GetField("Stacks", BindingFlags.Static | BindingFlags.NonPublic);
                if (entriesField != null)
                {
                    var entries = (System.Collections.IDictionary)entriesField.GetValue(null);
                    var list = (System.Collections.ICollection)entries["s11.counter"];
                    Assert(list.Count == 1, $"control stack leaked! expected 1 entry after 120 frames, got {list.Count}");
                }
            }
            Assert(!GameControlArbitratorHost.Instance.TryGetEffective("s11.counter", out _),
                "disposing ScriptSandbox must clean its controls");
            using (var blocked = new ScriptSandbox("com.test.sb.atomics",
                "function onUpdate(ctx) { Atomics.wait({}, 0, 1, 200); }",
                new FakePackageContext("com.test.sb.atomics"), CoreServices.Instance))
            {
                var fctx2 = new FrameContext(0.1, 1.0, 0.2, 0.016f, 0.016f, 0, 120f, 1f, false);
                blocked.OnFrameUpdate(fctx2);
                Assert(blocked.IsFaulted, "Atomics/SharedArrayBuffer blocking primitives must be disabled in the sandbox");
            }
            using (var blockedSab = new ScriptSandbox("com.test.sb.sab",
                "function onUpdate(ctx) { var b = new SharedArrayBuffer(8); }",
                new FakePackageContext("com.test.sb.sab"), CoreServices.Instance))
            {
                var fctx3 = new FrameContext(0.1, 1.0, 0.2, 0.016f, 0.016f, 0, 120f, 1f, false);
                blockedSab.OnFrameUpdate(fctx3);
                Assert(blockedSab.IsFaulted, "SharedArrayBuffer must be unavailable in the sandbox");
            }
        }

        // ------------------------------------------------------------------
        // S11: Faults in optional hooks (CanMigrate/TryMigrate/CollectExportAssets) do NOT trip module
        // ------------------------------------------------------------------
        private static void Test_S11_OptionalHooksNonFatal()
        {
            var guarded = new FaultGuardedModule("com.test.opt", new ThrowingOptionalHooksModule());
            Assert(!guarded.CanMigrate("a", "1", "2"), "throwing CanMigrate returns false");
            Assert(!guarded.TryMigrate("a", "1", "2", new Dictionary<string, object>(), out _), "throwing TryMigrate returns false");
            Assert(guarded.CollectExportAssets(Array.Empty<IParamSnapshot>()) == null,
                "a failed export hook must signal failure rather than a confirmed empty asset list");
            Assert(!guarded.Faulted, "S11 REGRESSION: optional hook fault permanently tripped the entire module!");
        }

        // ------------------------------------------------------------------
        // S12: 0-param manifest rejects undeclared key + SnapshotReader reads Enum/Vector2/Color
        // ------------------------------------------------------------------
        private static void Test_S12_ZeroParamAndSnapshotReader()
        {
            string zeroJson = @"{
              ""schema"": 2,
              ""packageId"": ""com.test.zero"",
              ""version"": ""2.0.0"",
              ""runtime"": { ""tier"": ""script"", ""script"": ""main.js"" },
              ""events"": [{
                ""id"": ""com.test.zero.ev"",
                ""kind"": ""action"",
                ""name"": { ""en"": ""Zero"" },
                ""params"": []
              }]
            }";
            var defs = EventManifest.ParsePackage(zeroJson, "zero.event", out string err);
            Assert(defs != null && defs.Count == 1, "parse failed: " + err);
            RegisterEventOffline(defs[0]);

            var level = CreateMinimalLevelData();
            var ev = CreateCommentEvent(1, "");
            var data = new EventInstanceData { Id = "com.test.zero.ev", PackageId = "com.test.zero", Uid = "z1" };
            level.levelEvents.Add(ev);
            LevelStorage.Attach(ev, data);

            Assert(LevelStorage.TryCreateMutation(ev, out var mut, out _), "mutation should succeed");
            Assert(!mut.TrySet("undeclaredKey", 42, out _), "S12 REGRESSION: 0-param manifest allowed writing undeclared key!");

            var dict = new Dictionary<string, object>
            {
                ["kind"] = "Decoration",
                ["vec"] = new object[] { 3.5, -2.25 },
                ["col"] = "#ff8040"
            };
            Assert(SnapshotReader.Get(dict, "kind", EventKind.Action) == EventKind.Decoration, "SnapshotReader.Get<Enum> failed");
            var v = SnapshotReader.Get(dict, "vec", Vector2.zero);
            Assert(Math.Abs(v.x - 3.5f) < 1e-4f && Math.Abs(v.y - (-2.25f)) < 1e-4f, $"SnapshotReader.Get<Vector2> failed: {v}");
            var c = SnapshotReader.Get(dict, "col", Color.black);
            Assert(Math.Abs(c.r - 1f) < 0.02f && Math.Abs(c.g - 0.502f) < 0.02f && Math.Abs(c.b - 0.251f) < 0.02f,
                $"SnapshotReader.Get<Color> failed: {c}");
        }

        // ------------------------------------------------------------------
        // Core invariants: OpaqueRoot, Reserved fields, Bake order, Provider mismatch, Depth/NaN
        // ------------------------------------------------------------------
        private static void Test_Core_OpaqueRootAndExtraFields()
        {
            var root99 = new Dictionary<string, object>
            {
                ["pev"] = JObject.Parse("{\"schema\":99,\"futureArray\":[1,2,3],\"customFlag\":true}")
            };
            var st99 = ChartDependencies.Read(root99);
            Assert(st99.OpaqueRoot != null, "schema 99 must be captured as OpaqueRoot");

            var level = CreateMinimalLevelData();
            ChartDependencies.Set(level, st99);
            var encoded = new Dictionary<string, object>();
            ChartDependencies.Write(level, encoded);
            Assert(encoded.TryGetValue("pev", out var outObj) && outObj is Dictionary<string, object> outDict &&
                   Convert.ToInt32(outDict["schema"]) == 99 && outDict.ContainsKey("futureArray"),
                "schema 99 opaque root was not preserved verbatim on Write!");

            var root2 = new Dictionary<string, object>
            {
                ["pev"] = JObject.Parse("{\"schema\":2,\"authorNote\":\"hello\",\"packages\":[]}")
            };
            var st2 = ChartDependencies.Read(root2);
            Assert(st2.ExtraRootFields.ContainsKey("authorNote"), "schema 2 extra field not preserved on Read");
        }

        private static void Test_Core_ReservedCarrierFields()
        {
            string badDeco = @"{
              ""schema"": 2,
              ""packageId"": ""com.test.baddeco"",
              ""version"": ""2.0.0"",
              ""runtime"": { ""tier"": ""script"", ""script"": ""main.js"" },
              ""events"": [{
                ""id"": ""com.test.baddeco.ev"",
                ""kind"": ""decoration"",
                ""name"": { ""en"": ""BadDeco"" },
                ""params"": [
                  { ""name"": ""maskingTarget"", ""type"": ""String"", ""default"": ""x"" }
                ]
              }]
            }";
            var defs = EventManifest.ParsePackage(badDeco, "baddeco.event", out string err);
            Assert(defs == null && !string.IsNullOrEmpty(err),
                "decoration manifest declaring reserved carrier field 'maskingTarget' must be rejected!");
        }

        private static void Test_Core_BakeOrderAndNoSilentDrop()
        {
            string manifestJson = @"{
              ""schema"": 2,
              ""packageId"": ""com.test.order"",
              ""version"": ""2.0.0"",
              ""runtime"": { ""tier"": ""script"", ""script"": ""main.js"" },
              ""events"": [{
                ""id"": ""com.test.order.ev"",
                ""kind"": ""action"",
                ""name"": { ""en"": ""Order"" },
                ""params"": [ { ""name"": ""seq"", ""type"": ""Int"", ""default"": 0 } ]
              }]
            }";
            var defs = EventManifest.ParsePackage(manifestJson, "order.event", out _);
            RegisterEventOffline(defs[0]);
            var vtype = EventRegistry.GetVirtualType("com.test.order.ev");

            var level = CreateMinimalLevelData();
            var encodedActions = new List<Dictionary<string, object>>();
            for (int i = 0; i < 20; i++)
            {
                var ev = CreateRawEvent(3, vtype, new Dictionary<string, object> { ["seq"] = i });
                var data = new EventInstanceData { Id = "com.test.order.ev", PackageId = "com.test.order", Uid = "ord_" + i };
                data.Raw["seq"] = i;
                level.levelEvents.Add(ev);
                LevelStorage.Attach(ev, data);
                encodedActions.Add(new Dictionary<string, object> { ["floor"] = 3, ["eventType"] = ((int)vtype).ToString() });
            }

            LevelStorage.Bake(level, encodedActions);
            Assert(encodedActions.Count == 20, $"expected 20 baked actions, got {encodedActions.Count}");
            for (int i = 0; i < 20; i++)
            {
                string comment = encodedActions[i]["comment"] as string;
                var parsed = EventInstanceData.ParseComment(comment, out _);
                Assert(parsed != null && parsed.Uid == "ord_" + i,
                    $"same-floor order broke at index {i}: got {parsed?.Uid}");
            }

            var orphanActions = new List<Dictionary<string, object>>
            {
                new Dictionary<string, object> { ["floor"] = 3, ["eventType"] = ((int)vtype).ToString() }
            };
            var emptyLevel = CreateMinimalLevelData();
            bool threw = false;
            try { LevelStorage.Bake(emptyLevel, orphanActions); }
            catch (InvalidOperationException) { threw = true; }
            Assert(threw, "Bake must throw on unbacked virtual action instead of silently deleting it!");
        }

        private static void Test_Core_ChangeOfProviderPreservation()
        {
            // Isolate provider identity check: same eventId AND same Int parameter type, differing ONLY in packageId!
            string otherPkg = @"{
              ""schema"": 2,
              ""packageId"": ""com.other.pkg"",
              ""version"": ""2.0.0"",
              ""runtime"": { ""tier"": ""script"", ""script"": ""main.js"" },
              ""events"": [{
                ""id"": ""shared.event"",
                ""kind"": ""action"",
                ""name"": { ""en"": ""Other"" },
                ""params"": [ { ""name"": ""mode"", ""type"": ""Int"", ""default"": 9 } ]
              }]
            }";
            var defs = EventManifest.ParsePackage(otherPkg, "other.event", out _);
            RegisterEventOffline(defs[0]);

            var level = CreateMinimalLevelData();
            var ev = CreateCommentEvent(1, "@PEV2 {\"s\":2,\"v\":\"2.0.0\",\"pkg\":\"com.original.pkg\",\"id\":\"shared.event\",\"uid\":\"prov_u1\",\"p\":{\"mode\":42}}");
            level.levelEvents.Add(ev);

            LevelStorage.Restore(level);
            Assert(LevelStorage.TryGetData(level.levelEvents[0], out var data), "event must attach");
            Assert(data.IsPlaceholder, "different packageId provider must stay placeholder even when param types match");
            Assert(data.ToComment().Contains("42"), "original parameter value 42 must remain intact");
            Assert(data.ToComment().Contains("\"com.original.pkg\""), "original packageId must remain intact");
        }

        private static void Test_Core_DepthLimitAndNaN()
        {
            // Build syntactically VALID deeply nested JSON (70 levels) vs shallow control group (5 levels).
            string shallowBody = "{\"id\":\"com.t.e\",\"v\":\"2.0.0\",\"uid\":\"u1\",\"p\":{\"x\":{\"a\":{\"b\":1}}}}";
            Assert(EventInstanceData.ParseBody(shallowBody, out string shallowErr) != null && shallowErr == null,
                "valid shallow JSON control group must parse cleanly");

            string deepInner = "1";
            for (int i = 0; i < 70; i++) deepInner = "{\"a\":" + deepInner + "}";
            string deepBody = "{\"id\":\"com.t.e\",\"v\":\"2.0.0\",\"uid\":\"u1\",\"p\":" + deepInner + "}";
            string deepComment = "@PEV2 " + deepBody;

            var parsed = EventInstanceData.ParseComment(deepComment, out string err);
            Assert(!string.IsNullOrEmpty(err) && parsed != null && parsed.IsPlaceholder && parsed.UnparsedPayload == deepComment,
                "valid over-deep JSON comment must degrade to lossless placeholder with depth error");
            Assert(EventInstanceData.ParseBody(deepBody, out string bodyErr) == null && !string.IsNullOrEmpty(bodyErr),
                "valid over-deep JSON ParseBody must return null with depth error");

            var pi = MakeProp("x", PropertyType.Float, 1.5f);
            bool ok = ParamCoercion.TryCoerce(pi, double.NaN, out _, out string coerceErr);
            Assert(!ok && !string.IsNullOrEmpty(coerceErr), "NaN float must be rejected cleanly by ParamCoercion");
        }

        // ------------------------------------------------------------------
        // Round-3 Independent Audit Regression Probes (A1-A14 + F21/F34)
        // ------------------------------------------------------------------
        private const string AuditId = "com.test.mig.ev";
        private const string AuditPkg = "com.test.mig";

        private static EventManifest RegisterAuditManifest(string pkg = AuditPkg, string id = AuditId)
        {
            var m = new EventManifest { Id = id, PackageId = pkg, Version = "2.0.0", SourcePath = "audit.event", Tier = RuntimeTier.Native };
            m.Params.Add(new ParamSpec { Name = "velocity", Type = "Int", Default = 5 });
            RegisterEventOffline(m);
            GCS.levelEventsInfo[((int)EventRegistry.GetVirtualType(m.Id)).ToString()].propertiesInfo["velocity"] = MakeProp("velocity", PropertyType.Int, 5);
            return m;
        }

        private static LevelData CreateAuditSample(string pJson, string ver = "2.0.0")
        {
            var l = CreateMinimalLevelData();
            var obj = new JObject { ["v"] = ver, ["id"] = AuditId, ["pkg"] = AuditPkg, ["uid"] = "abc", ["p"] = JObject.Parse(pJson) };
            l.levelEvents.Add(CreateCommentEvent(1, "@PEV2 " + obj.ToString(Newtonsoft.Json.Formatting.None)));
            return l;
        }

        private static Dictionary<string, object> EncodeStubRow(LevelData l) =>
            new Dictionary<string, object> { ["floor"] = 1, ["eventType"] = ((int)l.levelEvents[0].eventType).ToString() };

        private static void Test_A1_ClipboardProviderMismatch()
        {
            RegisterAuditManifest();
            var first = CreateAuditSample("{velocity:77}");
            LevelStorage.Restore(first);
            var src = first.levelEvents[0];
            var clipboard = src.Copy();
            LevelStorage.PropagateCopy(src, clipboard);

            LevelStorage.Clear();
            EventRegistry.ClearChart();
            RegisterAuditManifest("other.pkg");

            var target = CreateMinimalLevelData();
            var paste = clipboard.CopyShallow();
            LevelStorage.PropagateCopy(clipboard, paste);
            PEV.Editor.EditorIntegration.CopyEventPatch.Postfix(clipboard, 1, paste);
            target.levelEvents.Add(paste);
            LevelStorage.EnsureUniqueIdentities(target);

            var snaps = LevelStorage.CollectSnapshots(target, "other.pkg");
            var root = new Dictionary<string, object>();
            ChartDependencies.Write(target, root);
            var rows = new List<Dictionary<string, object>> { EncodeStubRow(target) };
            LevelStorage.Bake(target, rows);
            Assert(snaps.Count == 0, "A1 REGRESSION: wrong provider received pasted instance");
            Assert(!JObject.FromObject(root).ToString().Contains("other.pkg"), "A1 REGRESSION: wrong provider written to chart dependencies");
        }

        private static void Test_A2_MigrateAfterTrustedDllUpgrade()
        {
            var m = RegisterAuditManifest();
            m.AssemblySha256 = new string('B', 64);
            var activeListField = typeof(ChartPackages).GetField("ActivePackages", BindingFlags.Static | BindingFlags.NonPublic);
            ((List<ChartPackages.LoadedPackage>)activeListField.GetValue(null)).Add(new ChartPackages.LoadedPackage
            {
                PackageId = AuditPkg,
                Primary = m,
                NativeModule = new FaultGuardedModule(AuditPkg, new RenameSpeedToVelocityMigrator())
            });

            var l = CreateAuditSample("{speed:99}", "1.0.0");
            var st = new ChartDependencies.State();
            st.Entries.Add(new ChartDependencies.Entry { PackageId = AuditPkg, Version = "1.0.0", Sha256 = new string('A', 64), File = "audit.event" });
            ChartDependencies.Set(l, st);

            var summary = LevelStorage.Restore(l);
            Assert(summary.Restored == 1, "A2 REGRESSION: trusted upgrade with matching migrator blocked: " + string.Join("; ", summary.Problems));
            Assert(LevelStorage.TryGetData(l.levelEvents[0], out var d) && d.Version == "2.0.0" && Convert.ToInt32(d.Raw["velocity"]) == 99,
                "A2 REGRESSION: migrated payload incorrect");
        }

        private static void Test_A3_OutOfRangeIntPreserved()
        {
            RegisterAuditManifest();
            var l = CreateAuditSample("{velocity:2147483648}");
            var summary = LevelStorage.Restore(l);
            Assert(summary.Placeholders == 1, "A3 REGRESSION: out-of-range Int32 must degrade to lossless placeholder instead of coercing to default!");
            Assert(LevelStorage.TryGetData(l.levelEvents[0], out var d), "placeholder data must remain attached");
            var payload = JObject.Parse(d.ToComment().Substring(6));
            Assert((long)payload["p"]["velocity"] == 2147483648L, "A3 REGRESSION: 2147483648 mutated to " + payload["p"]["velocity"]);
        }

        private static void Test_A4_StaleHandleAfterReconcile()
        {
            RegisterAuditManifest();
            var l = CreateAuditSample("{velocity:11}");
            LevelStorage.Restore(l);
            Assert(LevelStorage.TryCreateMutation(l.levelEvents[0], out var edit, out _), "setup mutation failed");
            LevelStorage.ReconcileActiveIndex(CreateMinimalLevelData());
            bool wrote = edit.TrySet("velocity", 22, out _);
            Assert(!edit.IsAlive && !wrote, $"A4 REGRESSION: stale handle alive={edit.IsAlive} wrote={wrote}");
        }

        private static void Test_A5_RejectedMigrationPreservesOriginal()
        {
            var m = RegisterAuditManifest();
            var activeListField = typeof(ChartPackages).GetField("ActivePackages", BindingFlags.Static | BindingFlags.NonPublic);
            ((List<ChartPackages.LoadedPackage>)activeListField.GetValue(null)).Add(new ChartPackages.LoadedPackage
            {
                PackageId = AuditPkg,
                Primary = m,
                NativeModule = new FaultGuardedModule(AuditPkg, new RenameSpeedToVelocityMigrator())
            });
            var l = CreateAuditSample("{speed:'fast'}", "1.0.0");
            string original = l.levelEvents[0].GetString("comment");
            var summary = LevelStorage.Restore(l);
            EventInstanceData d = null;
            Assert(summary.Placeholders == 1 && LevelStorage.TryGetData(l.levelEvents[0], out d), "setup failed");
            Assert(d.ToComment() == original, "A5 REGRESSION: failed migration mutated read-only original: " + d.ToComment());
        }

        private static void Test_A6_MigrationPreservesNestedObject()
        {
            var m = RegisterAuditManifest();
            var activeListField = typeof(ChartPackages).GetField("ActivePackages", BindingFlags.Static | BindingFlags.NonPublic);
            ((List<ChartPackages.LoadedPackage>)activeListField.GetValue(null)).Add(new ChartPackages.LoadedPackage
            {
                PackageId = AuditPkg,
                Primary = m,
                NativeModule = new FaultGuardedModule(AuditPkg, new RenameSpeedToVelocityMigrator())
            });
            var l = CreateAuditSample("{speed:1,unknown:{keep:true}}", "1.0.0");
            var summary = LevelStorage.Restore(l);
            EventInstanceData d = null;
            Assert(summary.Restored == 1 && LevelStorage.TryGetData(l.levelEvents[0], out d), "setup failed");
            Assert(d.Raw["unknown"].Type == JTokenType.Object && (bool)d.Raw["unknown"]["keep"],
                "A6 REGRESSION: untouched nested object flattened to " + d.Raw["unknown"].Type);
        }

        private static void Test_A7_BakeMissingEncodedRowThrows()
        {
            RegisterAuditManifest();
            var l = CreateAuditSample("{velocity:11}");
            Assert(LevelStorage.Restore(l).Restored == 1, "setup failed");
            var emptyRows = new List<Dictionary<string, object>>();
            bool threw = false;
            try { LevelStorage.Bake(l, emptyRows); }
            catch (InvalidOperationException) { threw = true; }
            Assert(threw, "A7 REGRESSION: Bake succeeded with 1 live custom action and 0 encoded rows!");
        }

        private static void Test_A8_JudgmentThrowRollsBack()
        {
            GameJudgmentHost.Instance.Register(AuditPkg, r =>
            {
                r.OverrideMargin = "Auto";
                throw new Exception("boom");
            });
            var res = HitMargin.TooEarly;
            GameJudgmentHost.EvaluateWithReentrancyGuard(0.02, 120f, 1f, 1.0, false, ref res);
            Assert(res == HitMargin.TooEarly, $"A8 REGRESSION: faulted interceptor changed TooEarly to {res}");
        }

        private static void Test_A9_NullFactoryCleansResources()
        {
            var g = new FaultGuardedModule(AuditPkg, new NullRuntimeSubscribingModule());
            var rt = g.CreateRuntime(new FakeSession { ResourceOwnerId = AuditPkg + "@rt-null" });
            Assert(rt == null, "factory returned null");
            Assert(GameSignalsHost.ActiveSubscriptionCount == 0,
                $"A9 REGRESSION: null factory leaked {GameSignalsHost.ActiveSubscriptionCount} signal subscription(s)");
            g.Dispose();
        }

        private static void Test_A10_InspectorWidgetScopedOwner()
        {
            var mod = new CaptureInspectorHostModule();
            using (var g = new FaultGuardedModule(AuditPkg, mod))
                g.CreateInspectorWidget(PEV.Editor.EditorHostImpl.Instance);
            Assert(!string.IsNullOrWhiteSpace(mod.CapturedOwner) && mod.CapturedOwner.StartsWith(AuditPkg + "@inspector-"),
                $"A10 REGRESSION: widget factory received invalid owner '{mod.CapturedOwner}'");
        }

        private static void Test_A11_PerPackageExtraFieldsRoundtrip()
        {
            RegisterAuditManifest();
            var l = CreateAuditSample("{velocity:1}");
            var root = new Dictionary<string, object>
            {
                ["pev"] = JObject.Parse("{schema:2,packages:[{packageId:'com.test.mig',version:'2.0.0',file:'audit.event',future:{keep:true}}]}")
            };
            ChartDependencies.Set(l, ChartDependencies.Read(root));
            Assert(LevelStorage.Restore(l).Restored == 1, "setup failed");
            ChartDependencies.Write(l, root);
            var doc = JObject.FromObject(root);
            Assert(doc.SelectToken("pev.packages[0].future.keep") != null && (bool)doc.SelectToken("pev.packages[0].future.keep"),
                "A11 REGRESSION: per-package future metadata dropped: " + doc.ToString(Newtonsoft.Json.Formatting.None));
        }

        private static void Test_A12_MissingProviderCopyPrefix()
        {
            RegisterAuditManifest();
            var first = CreateAuditSample("{velocity:77}");
            Assert(LevelStorage.Restore(first).Restored == 1, "setup failed");
            var src = first.levelEvents[0];
            var clipboard = src.Copy();
            LevelStorage.PropagateCopy(src, clipboard);

            LevelStorage.Clear();
            EventRegistry.ClearChart();

            // Simulate Harmony's LevelEventCopyShallowPatch.Prefix intercepting CopyShallow when provider is absent
            var prefix = typeof(LevelStorage.LevelEventCopyShallowPatch).GetMethod("Prefix", BindingFlags.NonPublic | BindingFlags.Static);
            object[] args = { clipboard, null };
            bool runOriginal = (bool)prefix.Invoke(null, args);
            var paste = args[1] as LevelEvent;
            Assert(!runOriginal && paste != null && paste.eventType == LevelEventType.EditorComment,
                "A12 REGRESSION: CopyShallow Prefix failed to intercept missing provider with portable EditorComment");
            Assert(LevelStorage.TryGetData(paste, out var d) && d.IsPlaceholder && paste.GetString("comment").Contains("@PEV2"),
                "A12 REGRESSION: portable EditorComment missing placeholder data/comment");
        }

        private static void Test_A13_AngularTimeDifference()
        {
            double got = double.NaN;
            GameJudgmentHost.Instance.Register(AuditPkg, r => got = r.TimeDiffSeconds);
            var patch = typeof(GameJudgmentHost).GetNestedType("MarginDegInterceptorPatch", BindingFlags.NonPublic);
            patch.GetMethod("Prefix", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null);
            float hit = (float)(Math.PI / 6.0);
            patch.GetMethod("Postfix", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { hit, 0f, true, 120f, 1f, 1.0, HitMargin.TooLate });
            double expected = hit * 60.0 / (Math.PI * 120.0);
            Assert(Math.Abs(got - expected) < 0.0001, $"A13 REGRESSION: expected ms={1000 * expected:F3}, got ms={1000 * got:F3}");
        }

        private static void Test_A14_BareVirtualNumericRejected()
        {
            RegisterAuditManifest();
            var l = CreateAuditSample("{velocity:11}");
            Assert(LevelStorage.Restore(l).Restored == 1, "setup failed");
            EventRegistry.ClearChart();
            LevelStorage.Clear();

            var rows = new List<Dictionary<string, object>> { l.levelEvents[0].Encode() };
            var root = new Dictionary<string, object> { ["actions"] = rows };
            bool threw = false;
            try { EncodePatch.Postfix(l, ref root); }
            catch (InvalidOperationException) { threw = true; }
            Assert(threw, "A14 REGRESSION: EncodePatch allowed bare virtual numeric eventType after registry clear!");
        }

        private static void Test_F21_F34_ExtensionsAndControls()
        {
            // F21: Capabilities must not be mutable via HashSet cast
            Assert(!(CoreServices.Instance.Capabilities is HashSet<string>), "Capabilities must be read-only wrapper");
            // F21: Extension registry registers, resolves, and cleans up by owner
            var ext = new FakeExtService();
            Assert(CoreServices.RegisterExtension("owner.ext", ext), "RegisterExtension should succeed");
            Assert(CoreServices.Instance.TryGetExtension<FakeExtService>(out var gotExt) && ReferenceEquals(gotExt, ext),
                "TryGetExtension should resolve registered service");
            ResourceScopeRegistry.CleanupOwner("owner.ext");
            Assert(!CoreServices.Instance.TryGetExtension<FakeExtService>(out _),
                "CleanupOwner must remove owner's registered extension");

            // F34: SetOrReplaceOverride must return the handle belonging to ownerA even when sorting moves it
            var hLow = GameControlArbitratorHost.Instance.SetOverride("owner.low", "f34.key", "low", 1);
            var hHigh = GameControlArbitratorHost.Instance.SetOverride("owner.high", "f34.key", "high", 10);
            var updatedLow = GameControlArbitratorHost.Instance.SetOrReplaceOverride("owner.low", "f34.key", "nowTop", 100);
            Assert(ReferenceEquals(hLow, updatedLow), "F34 REGRESSION: SetOrReplaceOverride returned wrong handle after sort!");
            hLow.Dispose();
            hHigh.Dispose();
        }

        // ------------------------------------------------------------------
        // Helpers & Mocks
        // ------------------------------------------------------------------
        private static void RegisterEventOffline(EventManifest m)
        {
            EventRegistry.RegisterAll(new[] { m });
            var vt = EventRegistry.GetVirtualType(m.Id);
            string key = ((int)vt).ToString();
            var info = (LevelEventInfo)FormatterServices.GetUninitializedObject(typeof(LevelEventInfo));
            info.name = key;
            info.type = vt;
            info.propertiesInfo = new Dictionary<string, ADOFAI.PropertyInfo>();
            foreach (var p in m.Params)
            {
                // Mirror real published metadata: the panel PropertyInfo carries the
                // manifest's declared type, not a blanket String placeholder.
                PropertyType declared;
                if (string.Equals(p.Type, "Choice", StringComparison.OrdinalIgnoreCase))
                    declared = PropertyType.Enum;
                else if (!Enum.TryParse(p.Type, true, out declared))
                    declared = PropertyType.String;
                info.propertiesInfo[p.Name] = MakeProp(p.Name, declared, p.Default);
            }
            GCS.levelEventsInfo[key] = info;
            GCS.levelEventTypeString[vt] = key;

            // Populate EventRegistry's TypeById/ByType/InfoByType directly without Unity Texture/Sprite creation
            var bf = BindingFlags.Static | BindingFlags.NonPublic;
            ((Dictionary<string, LevelEventType>)typeof(EventRegistry).GetField("TypeById", bf).GetValue(null))[m.Id] = vt;
            ((Dictionary<LevelEventType, EventManifest>)typeof(EventRegistry).GetField("ByType", bf).GetValue(null))[vt] = m;
            ((Dictionary<LevelEventType, LevelEventInfo>)typeof(EventRegistry).GetField("InfoByType", bf).GetValue(null))[vt] = info;
        }

        private static LevelData CreateMinimalLevelData()
        {
            var level = (LevelData)FormatterServices.GetUninitializedObject(typeof(LevelData));
            level.levelEvents = new EventsArray<LevelEvent>();
            level.decorations = new DecorationsArray<LevelEvent>();
            return level;
        }

        private static LevelEvent CreateCommentEvent(int floor, string comment) =>
            CreateRawEvent(floor, LevelEventType.EditorComment, new Dictionary<string, object> { ["comment"] = comment });

        private static LevelEvent CreateRawEvent(int floor, LevelEventType type, Dictionary<string, object> data)
        {
            var ev = (LevelEvent)FormatterServices.GetUninitializedObject(typeof(LevelEvent));
            _levelEventFloorField.SetValue(ev, floor);
            _levelEventTypeField.SetValue(ev, type);
            _levelEventDataField.SetValue(ev, data ?? new Dictionary<string, object>());
            _levelEventDisabledField?.SetValue(ev, new Dictionary<string, bool>());
            string key = type == LevelEventType.EditorComment ? "EditorComment" : ((int)type).ToString();
            if (GCS.levelEventsInfo.TryGetValue(key, out var info))
                _levelEventInfoField?.SetValue(ev, info);
            ev.active = true;
            return ev;
        }

        private sealed class FakeSession : IRuntimeSession
        {
            public string ResourceOwnerId { get; set; }
            public bool IsCompileOnly { get; set; }
            public bool IsEditorPlaytest { get; set; }
            public int StartFloor { get; set; }
            public IReadOnlyList<IParamSnapshot> PackageInstances { get; set; } = Array.Empty<IParamSnapshot>();
        }

        private sealed class FakeEditorHost : IEditorHost
        {
            public string ResourceOwnerId => null;
            public bool IsInEditor => true;
            public bool IsPlayingInEditor => false;
            public int CurrentFloor => 0;
            public IReadOnlyList<IParamSnapshot> AllInstances => Array.Empty<IParamSnapshot>();
            public IReadOnlyList<IParamSnapshot> SelectedInstances => Array.Empty<IParamSnapshot>();
            public IDisposable BeginTransaction(string label = null) => null;
            public void NotifyPreviewDirty(EventUid? uid = null) { }
            public void ReportDiagnostic(DiagnosticLevel level, string message) { }
            public EventUid? CreateInstance(string eventId, int floor, IReadOnlyDictionary<string, object> initialParams = null) => null;
            public bool DeleteInstance(EventUid uid) => false;
            public bool MoveInstance(EventUid uid, int targetFloor) => false;
            public void SelectInstances(IReadOnlyList<EventUid> uids) { }
            public bool SetTag(EventUid uid, string tag) => false;
            public bool SetEnabled(EventUid uid, bool enabled) => false;
            public IReadOnlyList<EventUid> DuplicateInstances(IReadOnlyList<EventUid> uids) => Array.Empty<EventUid>();
        }

        private sealed class FakePackageContext : IPackageContext
        {
            private readonly NullLogger _log = new NullLogger();
            public string PackageId { get; }
            public string Version => "1.0.0";
            public string PackageFileName => PackageId + ".event";
            public string PackageFullPath => Path.Combine(Path.GetTempPath(), PackageFileName);
            public string AssemblySha256 => "";
            public string ChartDirectory => Path.GetTempPath();
            public string CacheDirectory => Path.GetTempPath();
            public IVirtualAssets Assets => null;
            public IModSettings Settings => null;
            public IPackageLogger Log => _log;
            public string LogErrors => _log.LastError;
            public FakePackageContext(string id) { PackageId = id; }
            public string ResolveChartFile(string relativePath) => null;
        }

        private sealed class NullLogger : IPackageLogger
        {
            public string LastError = "";
            public void Info(string message) { }
            public void Warn(string message) { }
            public void Error(string message, Exception ex = null) { LastError = message + (ex != null ? " | " + ex.Message : ""); }
        }

        private sealed class DummyScopedModule : IPevEventModule
        {
            private readonly string _pkgId;
            internal bool ThrowOnEditorUpdate;
            internal DummyScopedModule(string pkgId) { _pkgId = pkgId; }
            public void Initialize(IPackageContext package, ICoreServices core) { }
            public IEventRuntime CreateRuntime(IRuntimeSession session) => new DummyRt(session.ResourceOwnerId, session.IsCompileOnly);
            public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) => new DummyPreview(this, editor.ResourceOwnerId);
            public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => null;
            public void Dispose() { }

            private sealed class DummyRt : IEventRuntime
            {
                private readonly string _owner;
                internal DummyRt(string owner, bool isCompile)
                {
                    _owner = owner;
                    CameraPassHost.Instance.RegisterPass(
                        new CameraPassDescriptor(_owner, "dummy", CameraTargetKind.Main, CameraPassStage.AfterPost, 0),
                        (s, d, c) => { });
                    if (!isCompile)
                    {
                        GameSignalsHost.Instance.Subscribe(_owner, GameSignalKind.Hit, _ => { });
                        GameControlArbitratorHost.Instance.SetOverride(_owner, "test.key", 100, 1);
                    }
                    else
                    {
                        GameControlArbitratorHost.Instance.SetOverride(_owner, "test.compileOnly", 1, 1);
                    }
                }
                public void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances) { }
                public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances) { }
                public void OnTrigger(IParamSnapshot instance, TriggerContext ctx) { }
                public void OnFrameUpdate(FrameContext ctx) { }
                public void OnLateUpdate(FrameContext ctx) { }
                public void OnPauseChanged(bool paused) { }
                public void OnRewind(RewindContext ctx) { }
                public void Dispose() { }
            }

            private sealed class DummyPreview : IEditorPreviewSession
            {
                private readonly DummyScopedModule _mod;
                internal DummyPreview(DummyScopedModule mod, string owner)
                {
                    _mod = mod;
                    CameraPassHost.Instance.RegisterPass(
                        new CameraPassDescriptor(owner, "dummy.preview", CameraTargetKind.Main, CameraPassStage.AfterPost, 0),
                        (s, d, c) => { });
                }
                public void OnInstancesChanged(IReadOnlyList<IParamSnapshot> instances) { }
                public void OnSelectionChanged(IReadOnlyList<IParamSnapshot> selection) { }
                public void OnTransactionApplied(EditorTransactionKind kind) { }
                public void OnEditorUpdate(float deltaTime) { if (_mod.ThrowOnEditorUpdate) throw new InvalidOperationException("preview boom"); }
                public void OnEditorLateUpdate(float deltaTime) { }
                public void Dispose() { }
            }
        }

        private sealed class FaultingSignalModule : IPevEventModule
        {
            private readonly string _pkgId;
            internal int SignalHits;
            internal FaultingSignalModule(string pkgId) { _pkgId = pkgId; }
            public void Initialize(IPackageContext package, ICoreServices core) { }
            public IEventRuntime CreateRuntime(IRuntimeSession session) => new SigRt(this, session.ResourceOwnerId);
            public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) => null;
            public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => null;
            public void Dispose() { }

            private sealed class SigRt : IEventRuntime
            {
                internal SigRt(FaultingSignalModule mod, string owner)
                {
                    GameSignalsHost.Instance.Subscribe(owner, GameSignalKind.Hit, _ => mod.SignalHits++);
                }
                public void OnCompileChart(IChartCompiler compiler, IReadOnlyList<IParamSnapshot> instances) { }
                public void OnSessionStart(IReadOnlyList<IParamSnapshot> instances) { }
                public void OnTrigger(IParamSnapshot instance, TriggerContext ctx) { }
                public void OnFrameUpdate(FrameContext ctx) => throw new InvalidOperationException("signal runtime boom");
                public void OnLateUpdate(FrameContext ctx) { }
                public void OnPauseChanged(bool paused) { }
                public void OnRewind(RewindContext ctx) { }
                public void Dispose() { }
            }
        }

        private sealed class RenameSpeedToVelocityMigrator : IPevEventModule, IPackageMigrator
        {
            public void Initialize(IPackageContext package, ICoreServices core) { }
            public IEventRuntime CreateRuntime(IRuntimeSession session) => null;
            public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) => null;
            public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => null;
            public void Dispose() { }
            public bool CanMigrate(string eventId, string fromVersion, string toVersion) =>
                eventId == "com.test.mig.ev" && fromVersion == "1.0.0" && toVersion == "2.0.0";
            public bool TryMigrate(string eventId, string fromVersion, string toVersion, IDictionary<string, object> parameters, out string error)
            {
                error = null;
                if (parameters.TryGetValue("speed", out var v))
                {
                    parameters["velocity"] = v;
                    parameters.Remove("speed");
                }
                return true;
            }
        }

        private sealed class FakeExtService { }

        private sealed class CaptureInspectorHostModule : IPevEventModule
        {
            public string CapturedOwner;
            public void Initialize(IPackageContext package, ICoreServices core) { }
            public IEventRuntime CreateRuntime(IRuntimeSession s) => null;
            public IEditorPreviewSession CreateEditorPreview(IEditorHost h) => null;
            public IInspectorWidget CreateInspectorWidget(IEditorHost h) { CapturedOwner = h?.ResourceOwnerId; return null; }
            public void Dispose() { }
        }

        private sealed class NullRuntimeSubscribingModule : IPevEventModule
        {
            public void Initialize(IPackageContext package, ICoreServices core) { }
            public IEventRuntime CreateRuntime(IRuntimeSession s)
            {
                GameSignalsHost.Instance.Subscribe(s.ResourceOwnerId, GameSignalKind.Hit, _ => { });
                return null;
            }
            public IEditorPreviewSession CreateEditorPreview(IEditorHost h) => null;
            public IInspectorWidget CreateInspectorWidget(IEditorHost h) => null;
            public void Dispose() { }
        }

        private sealed class ThrowingOptionalHooksModule : IPevEventModule, IPackageMigrator, IExportAssetProvider
        {
            public void Initialize(IPackageContext package, ICoreServices core) { }
            public IEventRuntime CreateRuntime(IRuntimeSession session) => null;
            public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) => null;
            public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => null;
            public void Dispose() { }
            public bool CanMigrate(string eventId, string fromVersion, string toVersion) => throw new Exception("canMigrate boom");
            public bool TryMigrate(string eventId, string fromVersion, string toVersion, IDictionary<string, object> parameters, out string error) => throw new Exception("tryMigrate boom");
            public IReadOnlyList<ExportAssetRequest> CollectExportAssets(IReadOnlyList<IParamSnapshot> instances) => throw new Exception("export boom");
        }
    }
}
