using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PEV.Loading;
using PEV.Model;
using PEV.Registry;
using PEV.Storage;

namespace PEV.Core.Tests
{
    internal static partial class Program
    {
        private static void RunLoadingTests()
        {
            Test("Loading_DecodeScope", () =>
            {
                var first = CreateMinimalLevelData();
                var temp = CreateMinimalLevelData();
                var outer = ChartPackages.Begin(first, "outer.adofai");
                ChartPackages.Prepare(first, new Dictionary<string, object>());
                var final = new Dictionary<string, object>();
                ChartPackages.Prepare(first, final);
                ChartPackages.Prepare(temp, new Dictionary<string, object>());
                var inner = ChartPackages.Begin(temp, "temp.adofai");
                ChartPackages.Prepare(temp, new Dictionary<string, object>());
                Assert(!ChartPackages.IsLoading(first) && ChartPackages.IsLoading(temp), "nested scope leaked");
                Assert(!ChartPackages.End(inner, true) && ChartPackages.IsLoading(first), "nested decode committed");
                Assert(ReferenceEquals(outer.Root, final), "last matching decode lost");
                Assert(!ChartPackages.End(outer, false) && !ChartPackages.IsLoading(first) &&
                    !ChartPackages.IsCurrent(first), "failed load committed");
            });

            Test("Loading_SaveAsMissingProvider", () =>
            {
                var level = CreateAuditSample("{velocity:77}");
                string target = typeof(Program).Assembly.Location;
                ChartPackages.NewDocument(level, target);
                Assert(ChartPackages.CurrentChartDirectory == null, "proposed path activated before write");
                var manifest = RegisterAuditManifest();
                Assert(LevelStorage.Restore(level).Restored == 1, "setup");
                var row = level.levelEvents[0];
                Assert(LevelStorage.TryGetData(row, out var data), "missing binding");
                string original = data.ToComment();
                // The game's PropertyInfo constructor requires Unity's mscorlib. Exercise
                // registration before host publication, as on a not-yet-ready editor.
                var hostInfo = GCS.levelEventsInfo;
                try
                {
                    GCS.levelEventsInfo = null;
                    ChartPackages.ConfirmSave(CreateMinimalLevelData(), target);
                    Assert(ChartPackages.SaveRevision == 0, "unrelated save changed document");
                    ChartPackages.ConfirmSave(level, target);
                    Assert(ChartPackages.SaveRevision == 1 && ChartPackages.CurrentChartDirectory == Path.GetDirectoryName(target),
                        "receipt did not bind destination");
                    Assert(data.IsPlaceholder && EventRegistry.TryGetById(manifest.Id, out var retained) &&
                        retained.IsPlaceholder && retained.PackageId == manifest.PackageId &&
                        EventRegistry.GetVirtualType(retained.Id) == row.eventType, "missing provider lost virtual identity");
                    var encoded = new List<Dictionary<string, object>> { EncodeStubRow(level) };
                    LevelStorage.Bake(level, encoded);
                    Assert((string)encoded.Single()["comment"] == original, "second save changed payload");
                    var root = new Dictionary<string, object>();
                    ChartDependencies.Write(level, root);
                    Assert(ChartDependencies.Read(root).Entries.Single().PackageId == manifest.PackageId, "lost source lock");
                }
                finally { GCS.levelEventsInfo = hostInfo; Objects.ObjectHost.Close(); }
            });

            Test("Loading_ExplicitSourceAndAmbiguity", () =>
            {
                PackageSnapshot Make(string id)
                {
                    var p = new PackageSnapshot { PackageId = id, Version = "2" };
                    p.Events.Add(new EventManifest { Id = "x", PackageId = id, Version = "2" });
                    return p;
                }
                var a = Make("a");
                var b = Make("b");
                var state = new ChartDependencies.State();
                var row = new EventInstanceData { Id = "x", PackageId = "b", Version = "2" };
                List<PackageSnapshot> Select(params PackageSnapshot[] sources) =>
                    PackageSelection.Resolve(sources, state, new[] { row }, new List<string>());
                Assert(Select(a, b).Single() == b && Select(b, a).Single() == b, "scan order chose owner");
                Assert(Select(a, b, Make("b")).Count == 0, "ambiguous owner silently substituted");
                row.PackageId = null;
                Assert(Select(a, b).Count == 0, "implicit ambiguous owner");
                state.Entries.Add(new ChartDependencies.Entry { PackageId = "b", Version = "2", Sha256 = new string('F', 64) });
                Assert(Select(b).Count == 0, "script satisfied DLL lock");
            });

            Test("Loading_TrustBatchAndPersistenceFailure", () =>
            {
                var gate = new TrustGate();
                gate.Load(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing", "trust.json"));
                var digest = new string('A', 64);
                EventManifest Make(string id) => new EventManifest { Id = id, PackageId = id, SourcePath = id + ".event",
                    Tier = RuntimeTier.Native, AssemblySha256 = digest, EntryType = id };
                gate.QueueIfNeeded(Make("a"), false);
                gate.QueueIfNeeded(Make("b"), true);
                var request = gate.Pending.Single();
                Assert(request.UsedByChart && request.Origins.Count == 2, "same digest lost a caller");
                Assert(!gate.ApprovePermanently(request) && !gate.IsTrusted(digest) && gate.HasPending,
                    "failed write granted permission");
                gate.ClearPending();
                gate.QueueIfNeeded(Make("c"));
                gate.DenyForSession(request);
                Assert(gate.HasPending && !gate.IsDeniedForSession(digest), "stale decision applied to new chart");
            });

            Test("Loading_NativeMetadata", () =>
            {
                var asm = typeof(Program).Assembly;
                var image = NativeImage.Inspect("runtime/test.dll", File.ReadAllBytes(asm.Location));
                Assert(image.FullName == asm.FullName && image.Mvid == asm.ManifestModule.ModuleVersionId,
                    "preflight differs from CLR identity");
            });

            Test("Loading_SnapshotAndCapabilities", () =>
            {
                var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pev-snapshot-" + Guid.NewGuid().ToString("N")));
                try
                {
                    File.WriteAllText(Path.Combine(dir.FullName, "manifest.json"),
                        @"{schema:2,version:'2.0.0',id:'fixture.x',kind:'action',runtime:{tier:'script',script:'main.js'},
                           capabilities:{required:['fixture.unavailable'],optional:['fixture.optional']},params:[]}");
                    PackageSnapshot Read(string script)
                    {
                        File.WriteAllText(Path.Combine(dir.FullName, "main.js"), script, new UTF8Encoding(false));
                        var report = new LoadReport();
                        EventLoader.AddFromPath(dir.FullName, report);
                        Assert(report.Errors.Count == 0, string.Join("; ", report.Errors));
                        return report.Packages.Single();
                    }
                    var original = Read("first");
                    var m = original.Events.Single();
                    var locked = ChartDependencies.Entry.For(m);
                    var replacement = Read("second");
                    Assert(!locked.Matches(replacement.Events.Single()), "same-version script replacement matched");
                    EventLoader.ReadResource(m, "main.js", 64)[0] = 0;
                    Assert(Encoding.UTF8.GetString(EventLoader.ReadResource(m, "main.js", 64)) == "first", "snapshot mutated");
                    Assert(EventLoader.MissingCapability(original, true) == "fixture.unavailable", "required feature ignored");
                }
                finally { dir.Delete(true); }
            });
        }
    }
}
