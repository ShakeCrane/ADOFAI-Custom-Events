using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using ADOFAI;
using PEV.Bridge;
using PEV.Contracts.Editor;
using PEV.Contracts.Game;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;
using PEV.Loading;
using PEV.Model;
using PEV.Runtime;
using PEV.Storage;

namespace PEV.Core.Tests
{
    internal static partial class Program
    {
        private static void RunRuntimeLtsTests()
        {
            Test("LTS_ObjectAndModuleGrants", TestScopedGrants);
            Test("LTS_EnabledScriptSlicesAndTimedTriggers", TestTimedTriggers);
            Test("LTS_ScriptControlBudgetAndRewind", TestControlBudget);
            Test("LTS_CompilerBatchAndScriptFeedback", TestCompilerBatches);
        }

        private static void TestScopedGrants()
        {
            const string key = "org.test.type", control = "test.session";
            var one = FaultGuardedModule.NextScopedOwner(key, "obj");
            var cached = ResourceScopeRegistry.ServicesFor(one, CoreServices.Instance);
            var two = FaultGuardedModule.NextScopedOwner(key, "obj");
            var current = ResourceScopeRegistry.ServicesFor(two, CoreServices.Instance);
            Assert(cached.Controls.SetOverride(one, control, 1) != null, "live object must be able to write");
            Assert(cached.Controls.SetOverride(two, control, 2) == null, "forged object grant");
            Assert(Task.Run(() => cached.Controls.SetOverride(one, control, 3)).Result == null, "off-thread write");
            ResourceScopeRegistry.CleanupOwner(one);
            Assert(!current.Controls.TryGetEffective(control, out _), "object retained control after close");
            Assert(current.Controls.SetOverride(two, control, 4) != null, "second object not active");
            cached.Controls.ClearOwner(two);
            Assert(cached.Controls.SetOverride(one, control, 5) == null &&
                cached.Game.Signals.SubscribeAll(one, _ => { }) == null &&
                current.Controls.TryGetEffective(control, out var value) && (int)value == 4, "expired object affected replacement");

            using var factory = new FaultGuardedModule(key, new NullRuntimeSubscribingModule());
            var issued = FaultGuardedModule.NextScopedOwner(key, "rt");
            Assert(factory.CreateRuntime(new FakeSession { ResourceOwnerId = issued }) == null &&
                !ResourceScopeRegistry.IsActive(issued) && GameSignalsHost.ActiveSubscriptionCount == 0,
                "null factory retained a valid grant");
            Assert(factory.CollectExportAssets(Array.Empty<IParamSnapshot>()).Count == 0, "no provider means no extra files");
            var inner = new RuntimeProbe();
            using var module = new FaultGuardedModule(key, inner);
            module.Initialize(new FakePackageContext(key), CoreServices.Instance);
            Assert(module.CreateRuntime(new FakeSession { ResourceOwnerId = two }) == null && ResourceScopeRegistry.IsActive(two),
                "object grant was captured as a runtime");
            Assert(module.CollectExportAssets(Array.Empty<IParamSnapshot>()) == null && !module.Faulted, "null became a known list");
            var runtimeId = FaultGuardedModule.NextScopedOwner(key, "rt");
            using (var runtime = module.CreateRuntime(new FakeSession { ResourceOwnerId = runtimeId }))
            {
                GameSignalsHost.Emit(GameSignalKind.Hit, 1, null, 0);
                Assert(runtime != null && current.Controls.TryGetEffective("test.signal", out _) &&
                       inner.Core.Controls.SetOverride(two, control, 8) == null, "wrong scope in callback");
            }
            Assert(!current.Controls.TryGetEffective("test.signal", out _) &&
                inner.Core.Controls.SetOverride(runtimeId, control, 8) == null && GameSignalsHost.ActiveSubscriptionCount == 0,
                "runtime callback survived its owner");
        }

        private sealed class RuntimeProbe : IPevEventModule, IExportAssetProvider, IEventRuntime
        {
            internal ICoreServices Core;
            internal IChartCompiler Cached;
            internal readonly List<string> Hits = new List<string>();
            public void Initialize(IPackageContext p, ICoreServices c) => Core = c;
            public IEventRuntime CreateRuntime(IRuntimeSession s)
            {
                if (!s.IsCompileOnly) Core.Game.Signals.SubscribeAll(s.ResourceOwnerId,
                    _ => Core.Controls.SetOverride("org.test.type", "test.signal", true));
                return this;
            }
            public void OnTrigger(IParamSnapshot i, TriggerContext c) => Hits.Add(i.Uid.Value + (c.IsStartReplay ? "*" : ""));
            public void OnCompileChart(IChartCompiler c, IReadOnlyList<IParamSnapshot> rows)
            {
                Cached = c;
                c.EmitNativeEvent(1, "SetConditionalEvents", null, out _);
            }
            public IReadOnlyList<ExportAssetRequest> CollectExportAssets(IReadOnlyList<IParamSnapshot> rows) => null;
            public IEditorPreviewSession CreateEditorPreview(IEditorHost editor) => null;
            public IInspectorWidget CreateInspectorWidget(IEditorHost editor) => null;
            public void OnSessionStart(IReadOnlyList<IParamSnapshot> rows) { }
            public void OnFrameUpdate(FrameContext f) { }
            public void OnLateUpdate(FrameContext f) { }
            public void OnPauseChanged(bool p) { }
            public void OnRewind(RewindContext c) { }
            public void Dispose() { }
        }

        private sealed class BeatChart : IChartQuery
        {
            public int TileCount => 5;
            public float BaseBpm => 60;
            public float SongOffsetMs => 0;
            public bool TryGetTile(int f, out TileInfo tile)
            {
                tile = new TileInfo(f, default, 0, 0, f == 2 ? 120 : 60, f, false, false);
                return true;
            }
            public double FloorToSeconds(int f) => f;
            public double SecondsToBeats(double s, int f) => s * (f == 2 ? 2 : 1);
            public double BeatsToSeconds(double b, int f) => b / (f == 2 ? 2 : 1);
            public int ResolveTargetFloor(int floor, string rel, int offset) => floor + offset;
        }

        private static void TestTimedTriggers()
        {
            IParamSnapshot Row(string id, string uid, int floor, double angle, bool active = true)
            {
                var ev = CreateCommentEvent(floor, "");
                ev.active = active;
                return new ParamSnapshotImpl(ev, new EventInstanceData { Uid = uid, Id = id, Effective = { ["angleOffset"] = angle } }, null);
            }
            var rows = new[] { Row("A", "late", 3, 0), Row("B", "off", 1, 0, false),
                Row("A", "zero", 2, -720), Row("A", "early", 1, -360), Row("C", "native", 1, 90) };
            var primary = new EventManifest { Tier = RuntimeTier.Hybrid, Id = "A", ScriptEntry = "a.js" };
            var pkg = new ChartPackages.LoadedPackage { Primary = primary, Events = { primary } };
            Assert(RuntimeHost.ScriptSlices(pkg, rows).Single().Rows.Count == 3, "one path received unrelated rows");
            pkg.Events.Add(new EventManifest { Id = "B", ScriptEntry = "b.js" });
            Assert(RuntimeHost.ScriptSlices(pkg, rows).Single().Path == "a.js", "disabled entry activated");
            var rt = new RuntimeProbe();
            var q = new TriggerSchedule(rows);
            q.Add(rt, rows);
            q.Reset(new BeatChart());
            void Tick(double t, int f, bool paused = false) => q.Dispatch(new FrameContext(t, 0, 0, 0, 0, f, 60, 1, paused));
            Tick(1, 2, true);
            Assert(rt.Hits.Count == 0, "triggered while paused");
            Tick(-1, 0);
            Tick(0, 0);
            Tick(4, 0);
            Assert(string.Join(",", rt.Hits) == "early,zero", "nonpositive times or floor gate lost");
            Tick(4, 3);
            Tick(4, 3);
            Assert(string.Join(",", rt.Hits) == "early,zero,native,late", "jump or repeat");
            rt.Hits.Clear();
            q.Reset(new BeatChart());
            Tick(3, 3);
            Assert(string.Join(",", rt.Hits) == "early*,zero*,native*,late", "checkpoint replay");
        }

        private static void TestControlBudget()
        {
            var context = new FakePackageContext("test.controls");
            using var sandbox = new ScriptSandbox(context.PackageId,
                "function onUpdate() { pev.controls.set('budget.live', true); }", context, CoreServices.Instance);
            var bridge = new ScriptSandbox.JsHostBridge(sandbox);
            for (int i = 0; i < 128; i++) Assert(bridge.setControl("budget." + i, "1", 0), "control within quota");
            Assert(!bridge.setControl("budget.more", "2", 0) && bridge.setControl("budget.0", "2", 0), "key quota or same-key update");
            bridge.clearControls();
            var big = "\"" + new string('汉', 200000) + "\"";
            Assert(bridge.setControl("budget.first", big, 0) && !bridge.setControl("budget.second", big, 0), "UTF-8 bytes not counted");
            Assert(bridge.setControl("budget.first", "1", 0) && bridge.setControl("budget.second", big, 0), "replacement kept old charge");
            Assert(!bridge.setControl("bad", "1 2", 0), "multiple JSON roots accepted");
            sandbox.OnRewind(new RewindContext(0, true));
            sandbox.OnFrameUpdate(default);
            Assert(bridge.getControl("budget.live") == "true" && bridge.getControl("budget.second") == "null", "rewind revoked live sandbox");
            ResourceScopeRegistry.CleanupOwner(sandbox.ScopeOwnerId);
            Assert(!bridge.setControl("stale", "1", 0) && bridge.getControl("budget.live") == "null", "bridge survived revoke");
        }

        private static void TestCompilerBatches()
        {
            foreach (var type in new[] { LevelEventType.Flash, LevelEventType.SetConditionalEvents })
            {
                var info = (LevelEventInfo)FormatterServices.GetUninitializedObject(typeof(LevelEventInfo));
                info.name = type.ToString();
                info.type = type;
                info.propertiesInfo = new Dictionary<string, ADOFAI.PropertyInfo>();
                if (type == LevelEventType.Flash)
                {
                    var duration = MakeProp("duration", PropertyType.Float, 1f);
                    duration.float_max = 10f;
                    info.propertiesInfo.Add("duration", duration);
                    foreach (var key in new[] { "startOpacity", "endOpacity" })
                    {
                        var opacity = MakeProp(key, PropertyType.Float, 0f);
                        opacity.float_max = 100;
                        info.propertiesInfo[key] = opacity;
                    }
                    foreach (var key in new[] { "startColor", "endColor" })
                        info.propertiesInfo[key] = MakeProp(key, PropertyType.Color, "ffffff");
                    var plane = MakeProp("plane", PropertyType.Enum, FlashPlane.Background);
                    plane.enumType = typeof(FlashPlane);
                    info.propertiesInfo["plane"] = plane;
                    var easeType = Type.GetType("DG.Tweening.Ease, DOTween", true);
                    var ease = MakeProp("ease", PropertyType.Enum, Enum.Parse(easeType, "Linear"));
                    ease.enumType = easeType;
                    info.propertiesInfo["ease"] = ease;
                }
                GCS.levelEventsInfo[info.name] = info;
                GCS.levelEventTypeString[type] = info.name;
            }
            var flash = new Dictionary<string, object> { ["duration"] = 2, ["plane"] = "Foreground",
                ["startColor"] = "ffffff", ["startOpacity"] = 36, ["endColor"] = "ffffff", ["endOpacity"] = 0, ["ease"] = "OutQuad" };
            Assert(ChartCompilerHost.TryCreateAction(4, 1, "Flash", flash, out _, out var error, true), "CameraWarp: " + error);
            var rows = new List<LevelEvent>();
            var conditional = new HashSet<int>();
            using var chart = new ChartCompilerHost(4, conditional, rows, new HashSet<int> { 3 });
            var context = new FakePackageContext("test.compile");
            var inner = new RuntimeProbe();
            using var module = new FaultGuardedModule(context.PackageId, inner);
            module.Initialize(context, CoreServices.Instance);
            using (var package = chart.BeginBatch())
            {
                using var rt = module.CreateRuntime(new FakeSession { ResourceOwnerId = FaultGuardedModule.NextScopedOwner(
                    context.PackageId, "compile"), IsCompileOnly = true });
                rt.OnCompileChart(package, Array.Empty<IParamSnapshot>());
                Assert(rows.Count == 1 && !inner.Cached.EmitNativeEvent(2, "Flash", null, out _), "stale compiler or missing row");
                using var script = new ScriptSandbox(context.PackageId, @"
                    pev.controls.set('compile.init',true);
                    function onCompile() {
                      if (!pev.native.emitCompile(2,'Flash',{duration:1})) throw Error('valid row');
                      if (pev.native.emitCompile(2,'Flash',[])) throw Error('invalid row');
                      pev.controls.set('compile.call',true);
                    }", context, CoreServices.Instance, true);
                script.OnCompileChart(package, Array.Empty<IParamSnapshot>());
                Assert(!script.IsFaulted && !inner.Core.Controls.TryGetEffective("compile.init", out _) &&
                       !inner.Core.Controls.TryGetEffective("compile.call", out _), "compile side effect or incorrect feedback: " + context.LogErrors);
                package.Commit();
            }
            Assert(rows.Count == 0 && conditional.Count == 0, "script rejection failed to roll back native rows");
            using (var next = chart.BeginBatch())
            {
                Assert(next.EmitNativeEvent(1, "SetConditionalEvents", null, out _), "rollback leaked a reservation");
                next.Commit();
            }
            using (var bad = chart.BeginBatch())
            {
                Assert(bad.EmitNativeEvent(2, "Flash", null, out _) && !bad.EmitNativeEvent(3, "Flash", null, out _), "repeat guard");
                bad.Commit();
            }
            Assert(rows.Count == 1 && rows[0].eventType == LevelEventType.SetConditionalEvents, "batch isolation");
            Assert(!ChartCompilerHost.TryCreateAction(4, 1, "SetConditionalEvents", null, out _, out _, true) &&
                   !ChartCompilerHost.TryCreateAction(4, 1, "Flash", new Dictionary<string, object> { ["duration"] = 11 }, out _, out _, true),
                   "instant path bypassed phase or range");
        }
    }
}
