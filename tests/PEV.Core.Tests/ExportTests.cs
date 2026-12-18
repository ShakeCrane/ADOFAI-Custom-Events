using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Microsoft.CSharp;
using Newtonsoft.Json.Linq;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Objects;
using PEV.Editor;
using PEV.Loading;
using PEV.Objects;
using PEV.Storage;

namespace PEV.Core.Tests
{
    internal static partial class Program
    {
        private static void RunExportTests()
        {
            void Case(string name, Action<string> body) => Test("Export_" + name, () =>
            {
                var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pev-export-" + Guid.NewGuid().ToString("N")));
                try { body(dir.FullName); }
                finally { dir.Delete(true); }
            });
            Case("PlainCommentsAndSubworld", TestExportRoute);
            Case("SourceAndArchive", TestExportArchive);
            Case("ProviderOnDisabledSubworldOnly", TestExportNative);
            Case("PackageFingerprint", TestExportHashes);
        }

        private static string ExportFixture(string file)
        {
            foreach (var start in new[] { Directory.GetCurrentDirectory(), AppDomain.CurrentDomain.BaseDirectory })
                for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                    if (File.Exists(Path.Combine(dir.FullName, file))) return Path.Combine(dir.FullName, file);
            throw new FileNotFoundException("Run tests from the repository or its build tree", file);
        }

        private static void ExportMustFail(Action test, string message)
        {
            try { test(); }
            catch (InvalidDataException e) when (e.Message.Contains(message)) { return; }
            throw new Exception("Export did not reject: " + message);
        }

        private static JObject ExportRow(string id, string package, JObject values = null, bool active = true, string uid = "one")
        {
            var data = new EventInstanceData { Id = id, PackageId = package, Version = "2.0.0", Uid = uid };
            if (values != null) foreach (var p in values.Properties()) data.Raw.Add(p.Name, p.Value);
            return new JObject { ["eventType"] = "EditorComment", ["floor"] = 3, ["active"] = active, ["comment"] = data.ToComment() };
        }

        private static void TestExportRoute(string dir)
        {
            var level = CreateMinimalLevelData();
            level.levelEvents.Add(CreateCommentEvent(1, "@PEV2 ordinary note"));
            var main = Path.Combine(dir, "main.adofai");
            var sub = Path.Combine(dir, "sub1.adofai");
            File.WriteAllText(Path.Combine(dir, "unused.event"), "unused");
            File.WriteAllText(sub, JObject.Parse("{ 'actions':[{ 'eventType':'EditorComment', 'comment':'@PEV2 plain note' }]," +
                "'decorations':[{ 'eventType':'AddDecoration', 'decorationImage':'pev/logo.png' }] }").ToString());
            Assert(!ChartExport.NeedsExport(level, main), "ordinary world replaced host export");
            File.WriteAllText(sub, new JObject { ["actions"] = new JArray(ExportRow("fx", "p")) }.ToString());
            Assert(ChartExport.NeedsExport(level, main), "subworld extension missed");
        }

        private static void TestExportArchive(string dir)
        {
            string package = Path.Combine(dir, "a.event");
            using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
            {
                zip.CreateEntry("run.js");
                using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open());
                writer.Write(JObject.Parse("{'schema':2,'packageId':'p','id':'fx','version':'2.0.0'," +
                    "'runtime':{'tier':'script','script':'run.js'},'params':[{'name':'path','type':'File','default':'a/图.bin'}]}").ToString());
            }
            string Chart(string owner) => new JObject { ["actions"] = new JArray(ExportRow("fx", owner)) }.ToString();
            void Check(string owner) => new ExportManifest(new ExportArchive(dir, null), null).AddChart("main.adofai", Chart(owner));
            ExportMustFail(() => Check("someone.else"), "someone.else");
            ExportMustFail(() => Check("p"), "a/图.bin");
            Directory.CreateDirectory(Path.Combine(dir, "a"));
            File.WriteAllText(Path.Combine(dir, "a/图.bin"), "abc");
            File.Copy(package, Path.Combine(dir, "b.event"));
            ExportMustFail(() => Check("p"), "ambiguous");
            File.Delete(Path.Combine(dir, "b.event"));
            var archive = new ExportArchive(dir, Path.Combine(dir, "stage"));
            var log = new List<string>();
            var plan = new ExportManifest(archive, log.Add);
            plan.AddChart("main.adofai", Chart("p"));
            const string digest = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
            var item = new ChartObject("u", 1, "{}", new[] { new ObjectAsset("a/图.bin", true, digest) });
            var objects = ObjectRecords.Replace(new ChartDependencies.State(), "Example.One/path", new[] { item });
            var world = new JObject { ["pev"] = new JObject { ["schema"] = 2, ["objects"] = objects } };
            plan.AddChart("sub1.adofai", world.ToString());
            Assert(archive.HasSubdirectories && log.Any(s => s.Contains("Example.One")), "lost directory or module");
            archive.AddFile("optional.bin", false);
            ExportMustFail(() => archive.AddFile("../unsafe", false), "unsafe");
            File.WriteAllText(Path.Combine(dir, "main.adofai"), "source");
            ExportMustFail(() => archive.AddFile("main.adofai"), "main.adofai");
            ExportMustFail(() => archive.AddChart("../sub2.adofai", "{}"), "Invalid world name");
            File.WriteAllText(Path.Combine(dir, "sub2.adofai"), "{}");
            ExportMustFail(() => archive.AddFile("sub2.adofai"), "Reserved archive name");
            ExportMustFail(() => archive.AddAbsolute(package), "Reserved archive name");
            string target = Path.Combine(dir, "out.adozip");
            archive.WriteZip(target);
            string dest = Path.Combine(dir, "reopen");
            ZipFile.ExtractToDirectory(target, dest);
            Assert(Directory.GetFiles(dest, "*", SearchOption.AllDirectories).Length == 4 &&
                File.ReadAllText(Path.Combine(dest, "a/图.bin")) == "abc", "nested path or deduplication failed");
            var reopened = new ExportManifest(new ExportArchive(dest, null), null);
            foreach (string name in new[] { "main.adofai", "sub1.adofai" }) reopened.AddChart(name, File.ReadAllText(Path.Combine(dest, name)));
            Assert(File.ReadAllText(Path.Combine(dir, "main.adofai")) == "source", "source changed");
        }

        // Compile against just the public contracts. UnityEngine.Object's native comparison
        // methods are unavailable here, so the game harness runs the rendering packages.
        private static void ExportTestModules(string dir)
        {
            const string source = @"
using System;
using System.Collections.Generic;
using PEV.Contracts.Editor;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Packages;
using PEV.Contracts.Storage;
public class Plain : IPevEventModule {
    protected IPackageContext package;
    public static int Open;
    public void Initialize(IPackageContext p, ICoreServices core) {
        if (core.HasCapability(""editor.structural-ops"") || (core.Editor != null && core.Editor.IsInEditor))
            throw new Exception(""live editor leaked"");
        package = p;
        Open++;
    }
    public IEventRuntime CreateRuntime(IRuntimeSession s) { throw new Exception(); }
    public IEditorPreviewSession CreateEditorPreview(IEditorHost e) { throw new Exception(); }
    public IInspectorWidget CreateInspectorWidget(IEditorHost e) { throw new Exception(); }
    public void Dispose() { if (package != null) Open--; }
}
public class Collector : Plain, IExportAssetProvider {
    public IReadOnlyList<ExportAssetRequest> CollectExportAssets(IReadOnlyList<IParamSnapshot> rows) {
        if (package == null || rows.Count != 1 || rows[0].Enabled || rows[0].Floor != 3 || rows[0].PackageId != package.PackageId)
            throw new Exception(""wrong document"");
        string path = rows[0].GetString(""side"");
        if (path == ""fail"") throw new Exception(""collect failed"");
        return new[] { new ExportAssetRequest(path), new ExportAssetRequest(""optional.bin"", false) };
    }
}";
            string dll = Path.Combine(dir, "ExportFixture.dll");
            var options = new CompilerParameters(new[] { typeof(IPevEventModule).Assembly.Location }, dll);
            using (var compiler = new CSharpCodeProvider())
            {
                var result = compiler.CompileAssemblyFromSource(options, source);
                Assert(!result.Errors.HasErrors, string.Join("; ", result.Errors.Cast<CompilerError>()));
            }
            foreach (string name in new[] { "Collector", "Plain" })
            {
                using var zip = ZipFile.Open(Path.Combine(dir, name + ".event"), ZipArchiveMode.Create);
                zip.CreateEntryFromFile(dll, "runtime/ExportFixture.dll");
                using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open());
                var config = JObject.Parse("{'schema':2,'version':'2.0.0','runtime':{'tier':'native'," +
                    "'assembly':'runtime/ExportFixture.dll'},'params':[{'name':'side','type':'String'}]}");
                config["id"] = name;
                config["runtime"]["entryType"] = name;
                writer.Write(config.ToString());
            }
        }

        private static void TestExportNative(string dir)
        {
            ExportTestModules(dir);
            var report = EventLoader.ScanChartDirectory(dir);
            Assert(report.Packages.Count == 2, string.Join("; ", report.Errors));
            string world = new JObject { ["actions"] = new JArray(
                ExportRow("Collector", "Collector", new JObject { ["side"] = "side.cube" }, false),
                ExportRow("Plain", "Plain", new JObject { ["side"] = "plain.txt" }, false, "two")) }.ToString();
            void Check() => new ExportManifest(new ExportArchive(dir, null), null).AddChart("sub1.adofai", world);
            var original = Plugin.Trust;
            var live = ChartPackages.Active.ToArray();
            try
            {
                Plugin.Trust = new TrustGate();
                ExportMustFail(Check, "Untrusted");
                var trusted = new JObject();
                foreach (var p in report.Packages) trusted[p.AssemblySha256] = new JObject();
                string store = Path.Combine(dir, "trusted.json");
                File.WriteAllText(store, new JObject { ["schema"] = 2, ["trusted"] = trusted }.ToString());
                Plugin.Trust.Load(store);
                ExportMustFail(Check, "side.cube");
                ExportMustFail(() => new ExportManifest(new ExportArchive(dir, null), null)
                    .AddChart("sub1.adofai", world.Replace("side.cube", "fail")), "Unknown asset list");
                File.WriteAllText(Path.Combine(dir, "side.cube"), "data");
                File.WriteAllText(Path.Combine(dir, "plain.txt"), "not an asset");
                var archive = new ExportArchive(dir, Path.Combine(dir, "stage"));
                var plan = new ExportManifest(archive, null);
                plan.AddChart("main.adofai", "{}");
                plan.AddChart("sub1.adofai", world);
                var names = archive.StagedFiles.Select(Path.GetFileName).ToArray();
                Assert(names.Length == 5 && names.Contains("side.cube") && !names.Contains("plain.txt"), string.Join(",", names));
                Assert(ChartPackages.Active.SequenceEqual(live), "export activated a package");
                var plugin = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "ExportFixture");
                Assert((int)plugin.GetType("Plain").GetField("Open").GetValue(null) == 0, "module leaked after export");
            }
            finally { Plugin.Trust = original; }
        }

        private static void TestExportHashes(string dir)
        {
            var vector = JObject.Parse(File.ReadAllText(ExportFixture("tools/abi/package-vector.json")));
            using (var zip = ZipFile.Open(Path.Combine(dir, "hash.event"), ZipArchiveMode.Create, Encoding.UTF8))
                foreach (var p in ((JObject)vector["entriesBase64"]).Properties())
                {
                    using var stream = zip.CreateEntry(p.Name).Open();
                    byte[] bytes = Convert.FromBase64String((string)p.Value);
                    stream.Write(bytes, 0, bytes.Length);
                }
            var report = EventLoader.ScanChartDirectory(dir);
            Assert(report.Packages.Count == 1, string.Join("; ", report.Errors));
            var package = report.Packages.Single();
            Assert(package.AssemblySha256 == (string)vector["sha256"], "v2 trust hash changed: " + package.AssemblySha256);
            Assert(package.ContentSha256V1 == (string)vector["contentSha256V1"], "package hash changed: " + package.ContentSha256V1);
        }
    }
}
