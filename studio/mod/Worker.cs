using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace PEV.Studio
{
    // One request at a time. All pipe I/O stays off the Unity thread.
    internal sealed class Worker : IDisposable
    {
        readonly Process child;
        readonly StreamWriter writer;
        readonly StringBuilder errors = new StringBuilder();
        internal bool Exited => child.HasExited;

        internal Worker(string directory)
        {
            var utf8 = new UTF8Encoding(false);
            var info = new ProcessStartInfo("node", "studio/server/bridge.mjs") {
                WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = utf8, StandardErrorEncoding = utf8
            };
            var game = Path.GetFullPath(Path.Combine(directory, "../.."));
            if (File.Exists(Path.Combine(game, "Mods/PEV.Core/PEV.Contracts.dll")))
                info.EnvironmentVariables["ADOFAI_GAME_DIR"] = game;
            child = Process.Start(info);
            child.ErrorDataReceived += (_, e) => { lock (errors) if (errors.Length < 4096) errors.AppendLine(e.Data); };
            child.BeginErrorReadLine();
            writer = new StreamWriter(child.StandardInput.BaseStream, utf8) { AutoFlush = true };
        }

        internal Task<JObject> Send(JObject request) => Task.Run(() => {
            writer.WriteLine(request.ToString(Formatting.None));
            var line = child.StandardOutput.ReadLine();
            if (line == null) throw new IOException("工具进程已退出，请检查 Node.js 版本。" + errors);
            using var reader = new JsonTextReader(new StringReader(line)) { DateParseHandling = DateParseHandling.None };
            var reply = JObject.Load(reader);
            if (reply["error"] != null) throw new InvalidOperationException((string)reply["error"]);
            return (JObject)reply["data"];
        });

        public void Dispose()
        {
            try { writer.Close(); } catch (IOException) { }
            child.Dispose();
        }
    }
}
