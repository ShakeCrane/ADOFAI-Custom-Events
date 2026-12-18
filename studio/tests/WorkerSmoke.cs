// Built by smoke.py in a private directory against the game's Newtonsoft.Json.
using System;
using System.IO;
using System.Reflection;
using System.Collections;
using Newtonsoft.Json.Linq;
using PEV.Studio;

static class Smoke
{
    static void Main(string[] args)
    {
        using var worker = new Worker(args[0]);
        JObject Ask(object args) => worker.Send(JObject.FromObject(args)).GetAwaiter().GetResult();
        var game = Environment.GetEnvironmentVariable("ADOFAI_GAME_DIR");
        var core = Path.Combine(game, "Mods/PEV.Core");
        var managed = Path.Combine(game, "A Dance of Fire and Ice_Data/Managed");
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) => {
            string file = new AssemblyName(e.Name).Name + ".dll";
            foreach (var dir in new[] { core, managed, Path.Combine(managed, "UnityModManager") }) {
                var path = Path.Combine(dir, file);
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        var dll = Assembly.LoadFrom(Path.Combine(core, "PEV.Core.dll"));
        var loader = dll.GetType("PEV.Loading.EventLoader", true);
        foreach (var template in new[] { "pulse", "showcase" }) {
            string name = "雾中测试" + template;
            var created = Ask(new { op = "create", name, template, packageId = "studio.test" });
            if ((string)created["name"] != name) throw new Exception("Incorrect pipe encoding");
            var built = Ask(new { op = "build", name, revision = (string)created["revision"], native = template == "showcase" });
            if (!File.Exists((string)built["output"])) throw new Exception("No output");
            var report = loader.GetMethod("ScanChartDirectory").Invoke(null, new object[] { Path.GetDirectoryName((string)built["output"]) });
            object Value(object obj, string key) => obj.GetType().GetField(key).GetValue(obj);
            foreach (var error in (IList)Value(report, "Errors")) throw new Exception(error.ToString());
            var package = ((IList)Value(report, "Packages"))[0];
            var hash = (string)package.GetType().GetProperty("ContentSha256V1").GetValue(package);
            if (hash != (string)built["contentSha256V1"] || (string)Value(package, "AssemblySha256") != (string)built["sha256"])
                throw new Exception("PEV.Core fingerprint mismatch");
            Console.WriteLine(template + "  " + hash);
        }
    }
}
