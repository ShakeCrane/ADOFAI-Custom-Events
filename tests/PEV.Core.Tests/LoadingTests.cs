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

            Test("Loading_ChoiceBudget_IsolatesOversizedPackageBeforePublish", () =>
            {
                ParamSpec Choice(string name, string option) => new ParamSpec
                {
                    Name = name,
                    Type = "Choice",
                    Options = new List<string> { option },
                    Default = option
                };
                int start = ChoiceEnumFactory.EmittedTypeCount;
                Assert(start <= 4090, "test suite already consumed unexpected Choice budget: " + start);

                var huge = new EventManifest { Id = "pkg.huge", PackageId = "pkg.huge" };
                for (int i = 0; i < 4097; i++) huge.Params.Add(Choice("p" + i, "H" + i));
                var planned = new HashSet<string>(StringComparer.Ordinal);
                Assert(!ChoiceEnumFactory.TryReservePackage(new[] { huge }, planned, out string hugeError) &&
                       planned.Count == 0 && ChoiceEnumFactory.EmittedTypeCount == start &&
                       !string.IsNullOrEmpty(hugeError), "4097-Choice package was not rejected before emission");

                // Leave room for exactly two new dropdown types.
                int fill = 4094 - ChoiceEnumFactory.EmittedTypeCount;
                for (int i = 0; i < fill; i++)
                {
                    var spec = Choice("fill", "Z" + start + "F" + i);
                    ChoiceEnumFactory.Prepare(new EventManifest { Id = "pkg.fill" }, spec);
                }
                Assert(ChoiceEnumFactory.EmittedTypeCount == 4094, "failed to fill Choice budget fixture");
                var publicBad = new EventManifest { Id = "pkg.publicOverflow", PackageId = "pkg.publicOverflow" };
                for (int i = 0; i < 3; i++) publicBad.Params.Add(Choice("p" + i, "Pub" + start + "X" + i));
                bool registerRejected = false;
                try { EventRegistry.RegisterAll(new[] { publicBad }); }
                catch (InvalidOperationException) { registerRejected = true; }
                Assert(registerRejected && ChoiceEnumFactory.EmittedTypeCount == 4094 &&
                       !EventRegistry.TryGetById(publicBad.Id, out _),
                    "public RegisterAll bypassed Choice budget preflight or emitted before rejection");
                var crossFirst = new EventManifest { Id = "pkg.crossFirst", PackageId = "pkg.crossFirst" };
                crossFirst.Params.Add(Choice("p0", "Cross" + start + "A"));
                EventRegistry.RegisterAll(new[] { crossFirst });
                var crossSecond = new EventManifest { Id = "pkg.crossSecond", PackageId = "pkg.crossSecond" };
                crossSecond.Params.Add(Choice("p0", "Cross" + start + "B"));
                crossSecond.Params.Add(Choice("p1", "Cross" + start + "C"));
                bool crossRejected = false;
                try { EventRegistry.RegisterAll(new[] { crossSecond }); }
                catch (InvalidOperationException) { crossRejected = true; }
                Assert(crossRejected && ChoiceEnumFactory.EmittedTypeCount == 4094 &&
                       !EventRegistry.TryGetById(crossSecond.Id, out _),
                    "pending Choice reservations were not carried across RegisterAll calls");

                var good = new EventManifest { Id = "pkg.good", PackageId = "pkg.good" };
                good.Params.Add(Choice("one", "G" + start + "One"));
                good.Params.Add(Choice("two", "G" + start + "Two"));
                var bad = new EventManifest { Id = "pkg.bad", PackageId = "pkg.bad" };
                bad.Params.Add(Choice("overflow", "B" + start + "Overflow"));
                Assert(ChoiceEnumFactory.TryReservePackage(new[] { good }, planned, out string goodError),
                    "fitting package was rejected: " + goodError);
                Assert(!ChoiceEnumFactory.TryReservePackage(new[] { bad }, planned, out string badError) &&
                       planned.Count == 2 && ChoiceEnumFactory.EmittedTypeCount == 4094 &&
                       !string.IsNullOrEmpty(badError), "over-budget package was not isolated without consuming slots");

                foreach (var spec in good.Params) ChoiceEnumFactory.Prepare(good, spec);
                Assert(ChoiceEnumFactory.EmittedTypeCount == 4096 && good.Params.All(p => !string.IsNullOrEmpty(p.ResolvedType)),
                    "reserved package did not publish within budget");
                bool limited = false;
                try { ChoiceEnumFactory.Prepare(bad, bad.Params[0]); }
                catch (ChoiceTypeLimitException) { limited = true; }
                Assert(limited && ChoiceEnumFactory.EmittedTypeCount == 4096,
                    "exhausted budget did not fail with the typed per-session limit");
                // A fitting dropdown that already exists is still reusable at the limit
                // (sharing is cache-only and must not fail once all slots are occupied).
                var reused = Choice("again", "G" + start + "One");
                ChoiceEnumFactory.Prepare(good, reused);
                Assert(reused.ResolvedType == good.Params[0].ResolvedType &&
                       ChoiceEnumFactory.EmittedTypeCount == 4096,
                    "existing cached Choice type became unusable or emitted again at limit");
            });
        }
    }
}
