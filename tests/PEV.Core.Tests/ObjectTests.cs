using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using PEV.Contracts.Objects;
using PEV.Objects;
using PEV.Storage;

namespace PEV.Core.Tests
{
    internal static partial class Program
    {
        private static void RunObjectTests()
        {
            const string a = "Example.One/path", b = "Example.Two/note";
            const string payload = "{ \"text\":\"原文\", \"n\":1.0 }\n";
            var item = new ChartObject("uid1", 4, payload, Array.Empty<ObjectAsset>());
            void MustReject(Action call)
            {
                try { call(); }
                catch (InvalidDataException) { return; }
                throw new Exception("unsafe operation succeeded");
            }

            Test("O1 object-only document, missing module, independent undo copy", () =>
            {
                var level = CreateMinimalLevelData();
                var undo = CreateMinimalLevelData();
                var state = new ChartDependencies.State();
                state.ExtraRootFields["objects"] = ObjectRecords.Replace(state, a, new[] { item });
                ChartDependencies.Set(level, state);
                ChartDependencies.Copy(level, undo);
                state.ExtraRootFields.Remove("objects");
                var root = new Dictionary<string, object>();
                ChartDependencies.Write(level, root);
                Assert(!root.ContainsKey("pev"), "empty partition leaked");
                ChartDependencies.Write(undo, root);
                var saved = ChartDependencies.Read(root);
                var restored = ObjectRecords.Read(saved).Single();
                Assert(restored.Type == a && restored.Record.Payload == payload && restored.Record.Version == 4, "payload changed");
                Assert(saved.Entries.Count == 0 && restored.Record.Assets.Count == 0, "injected dependency");
            });
            Test("O2 conflicting UID and unknown formats cannot be overwritten", () =>
            {
                var state = new ChartDependencies.State();
                state.ExtraRootFields["objects"] = ObjectRecords.Replace(state, a, new[] { item });
                MustReject(() => ObjectRecords.Replace(state, b, new[] { item }));
                MustReject(() => ObjectRecords.Replace(state, a, new[] { item, item }));
                var second = new ChartObject("uid2", 1, "other", Array.Empty<ObjectAsset>());
                state.ExtraRootFields["objects"] = ObjectRecords.Replace(state, b, new[] { second });
                state.ExtraRootFields["objects"] = ObjectRecords.Replace(state, b, Array.Empty<ChartObject>());
                Assert(ObjectRecords.Read(state).Single().Record.Uid == "uid1", "cross-type removal");
                foreach (var raw in new JToken[] { new JValue("legacy"), JObject.Parse("{schema:4,records:[]}"),
                    JObject.Parse("{schema:1,records:[{type:'a/b',uid:'1',payload:'x',version:1}]}" ) })
                {
                    state.ExtraRootFields["objects"] = raw;
                    MustReject(() => ObjectRecords.Replace(state, a, new[] { item }));
                    MustReject(() => ObjectRecords.ExportFiles(state, null, null));
                    Assert(JToken.DeepEquals(state.ExtraRootFields["objects"], raw), "opaque partition changed");
                }
            });
            Test("O3 explicit dependencies, traversal, missing and replaced assets", () =>
            {
                string dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).FullName;
                try
                {
                    const string digest = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
                    var state = new ChartDependencies.State();
                    void WithAsset(string path, bool required)
                    {
                        var r = new ChartObject("uid1", 1, "", new[] { new ObjectAsset(path, required, digest) });
                        state.ExtraRootFields["objects"] = ObjectRecords.Replace(state, a, new[] { r });
                    }
                    MustReject(() => WithAsset("../a.txt", true));
                    WithAsset("a.txt", false);
                    Assert(ObjectRecords.ExportFiles(state, dir, null).Count == 0, "missing optional file");
                    WithAsset("a.txt", true);
                    MustReject(() => ObjectRecords.ExportFiles(state, dir, null));
                    var file = Path.Combine(dir, "a.txt");
                    File.WriteAllText(file, "abc");
                    Assert(ObjectRecords.ExportFiles(state, dir, null).Single() == file, "asset not included");
                    File.WriteAllText(file, "xyz");
                    MustReject(() => ObjectRecords.ExportFiles(state, dir, null));
                }
                finally { Directory.Delete(dir, true); }
            });
        }
    }
}
