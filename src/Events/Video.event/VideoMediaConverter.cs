using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using PEV.Contracts.Packages;
using UnityEngine;

namespace PEV.Events.Video
{
    /// <summary>
    /// Self-contained FFmpeg remux/transcode cache owned entirely by Video.event (zero code in PEV.Core).
    /// Identifies containers by header bytes (not extension), converts unsupported containers/codecs
    /// via remux-first with H.264+AAC transcode fallback, and kills active FFmpeg jobs on exit/unload.
    /// </summary>
    internal sealed class VideoMediaConverter : IDisposable
    {
        internal sealed class ConversionState
        {
            public string TargetPath;
            public volatile bool Done;
            public volatile bool Failed;
            public string Error;
        }

        private readonly IPackageContext _pkg;
        private readonly object _lock = new object();
        private readonly Dictionary<string, ConversionState> _jobs = new Dictionary<string, ConversionState>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<Process> _activeProcs = new HashSet<Process>();
        private volatile bool _disposed;
        private string _ffmpegPath;

        internal VideoMediaConverter(IPackageContext pkg)
        {
            _pkg = pkg;
            try { Application.quitting += CancelAll; } catch { }
        }

        internal static bool NeedsPreConversion(string path)
        {
            string c = DetectContainer(path);
            return c == "matroska" || c == "flv" || c == "ogg" || c == "mpeg-ts";
        }

        internal static string DetectContainer(string path)
        {
            try
            {
                using (var fs = File.OpenRead(path))
                {
                    var head = new byte[192];
                    int read = fs.Read(head, 0, head.Length);
                    if (read < 12) return "unknown";
                    if (head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3)
                    {
                        string ascii = Encoding.ASCII.GetString(head, 0, Math.Min(read, 96));
                        return ascii.IndexOf("webm", StringComparison.OrdinalIgnoreCase) >= 0 ? "webm" : "matroska";
                    }
                    if (head[0] == 'R' && head[1] == 'I' && head[2] == 'F' && head[3] == 'F' &&
                        head[8] == 'A' && head[9] == 'V' && head[10] == 'I') return "avi";
                    if (head[0] == 'F' && head[1] == 'L' && head[2] == 'V') return "flv";
                    if (head[0] == 'O' && head[1] == 'g' && head[2] == 'g' && head[3] == 'S') return "ogg";
                    if (head[4] == 'f' && head[5] == 't' && head[6] == 'y' && head[7] == 'p') return "isobmff";
                    if (head[0] == 0x30 && head[1] == 0x26 && head[2] == 0xB2 && head[3] == 0x75) return "asf";
                    if (read >= 189 && head[0] == 0x47 && head[188] == 0x47) return "mpeg-ts";
                }
            }
            catch { }
            return "unknown";
        }

        internal ConversionState EnsureConverted(string sourcePath, bool forceTranscode)
        {
            if (_disposed)
                return new ConversionState { Failed = true, Error = "converter disposed", Done = true };

            string stamp = "";
            try
            {
                var fi = new FileInfo(sourcePath);
                if (fi.Exists) stamp = $"|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
            }
            catch { }

            string key = sourcePath + stamp + (forceTranscode ? "|transcode" : "|auto");
            lock (_lock)
            {
                if (_disposed)
                    return new ConversionState { Failed = true, Error = "converter disposed", Done = true };
                if (_jobs.TryGetValue(key, out var existing))
                {
                    // Allow retry after failure (e.g. user installed FFmpeg or unlocked file) instead of caching failure forever.
                    if (!(existing.Done && existing.Failed))
                        return existing;
                    _jobs.Remove(key);
                }
                var job = new ConversionState();
                _jobs[key] = job;
                ThreadPool.QueueUserWorkItem(_ => RunConversion(sourcePath, forceTranscode, job));
                return job;
            }
        }

        private void RunConversion(string sourcePath, bool forceTranscode, ConversionState job)
        {
            if (_disposed)
            {
                job.Failed = true;
                job.Error = "converter disposed";
                job.Done = true;
                return;
            }
            try
            {
                string cacheDir = _pkg.CacheDirectory;
                if (string.IsNullOrEmpty(cacheDir) || _disposed)
                {
                    job.Failed = true;
                    job.Error = "converter disposed";
                    job.Done = true;
                    return;
                }
                Directory.CreateDirectory(cacheDir);
                string hash = ComputeFingerprint(sourcePath, forceTranscode);
                string target = Path.Combine(cacheDir, hash + ".mp4");
                if (File.Exists(target) && new FileInfo(target).Length > 1024)
                {
                    job.TargetPath = target;
                    job.Done = true;
                    return;
                }

                string ffmpeg = FindFfmpeg();
                if (string.IsNullOrEmpty(ffmpeg))
                {
                    job.Failed = true;
                    job.Error = "ffmpeg not found on system PATH or package cache";
                    job.Done = true;
                    return;
                }

                string tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp.mp4";
                try
                {
                    bool ok = false;
                    if (!forceTranscode && !_disposed)
                    {
                        // Fast lossless remux first
                        string remuxArgs = Quote("-nostdin", "-y", "-v", "error", "-i", sourcePath, "-c", "copy", "-movflags", "+faststart", tmp);
                        ok = RunFfmpeg(ffmpeg, remuxArgs) && File.Exists(tmp) && new FileInfo(tmp).Length > 1024;
                    }
                    if (!ok && !_disposed)
                    {
                        if (File.Exists(tmp)) try { File.Delete(tmp); } catch { }
                        string transcodeArgs = Quote(
                            "-nostdin", "-y", "-v", "error", "-i", sourcePath,
                            "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p",
                            "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", tmp);
                        ok = RunFfmpeg(ffmpeg, transcodeArgs) && File.Exists(tmp) && new FileInfo(tmp).Length > 1024;
                    }

                    if (!ok || _disposed)
                    {
                        job.Failed = true;
                        job.Error = _disposed ? "conversion cancelled" : ("ffmpeg conversion failed for " + Path.GetFileName(sourcePath));
                        job.Done = true;
                        return;
                    }

                    if (File.Exists(target)) File.Replace(tmp, target, null);
                    else File.Move(tmp, target);
                    job.TargetPath = target;
                    job.Done = true;
                }
                finally
                {
                    if (File.Exists(tmp)) try { File.Delete(tmp); } catch { }
                }
            }
            catch (Exception e)
            {
                job.Failed = true;
                job.Error = e.Message;
                job.Done = true;
            }
        }

        private bool RunFfmpeg(string ffmpeg, string args)
        {
            if (_disposed) return false;
            Process proc = null;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                proc = new Process { StartInfo = psi };
                // Drain stdout/stderr asynchronously so FFmpeg can never deadlock on a full pipe buffer!
                proc.OutputDataReceived += (_, __) => { };
                proc.ErrorDataReceived += (_, __) => { };
                if (!proc.Start()) return false;
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                lock (_lock)
                {
                    if (_disposed)
                    {
                        try { if (!proc.HasExited) proc.Kill(); } catch { }
                        return false;
                    }
                    _activeProcs.Add(proc);
                }

                proc.WaitForExit(180000);
                return !_disposed && proc.HasExited && proc.ExitCode == 0;
            }
            catch { return false; }
            finally
            {
                if (proc != null)
                {
                    lock (_lock) _activeProcs.Remove(proc);
                    try { if (!proc.HasExited) proc.Kill(); } catch { }
                    try { proc.Dispose(); } catch { }
                }
            }
        }

        private string FindFfmpeg()
        {
            if (!string.IsNullOrEmpty(_ffmpegPath) && File.Exists(_ffmpegPath)) return _ffmpegPath;

            // Security: NEVER execute an untrusted ffmpeg.exe dropped inside a chart directory!
            // Only search system PATH (or user's explicit package cache directory).
            string cacheCandidate = Path.Combine(_pkg.CacheDirectory, "ffmpeg.exe");
            if (File.Exists(cacheCandidate)) return _ffmpegPath = cacheCandidate;

            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in pathEnv.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    string p = Path.Combine(dir.Trim(), "ffmpeg.exe");
                    if (File.Exists(p)) return _ffmpegPath = p;
                }
                catch { }
            }
            return null;
        }

        private static string ComputeFingerprint(string path, bool forceTranscode)
        {
            var fi = new FileInfo(path);
            using (var sha = SHA256.Create())
            {
                byte[] meta = Encoding.UTF8.GetBytes($"{path}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}|{(forceTranscode ? "t" : "r")}");
                sha.TransformBlock(meta, 0, meta.Length, null, 0);
                var buf = new byte[Math.Min(65536, fi.Length)];
                using (var fs = File.OpenRead(path))
                {
                    int r = fs.Read(buf, 0, buf.Length);
                    sha.TransformFinalBlock(buf, 0, r);
                }
                var sb = new StringBuilder(32);
                for (int i = 0; i < 16; i++) sb.Append(sha.Hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static string Quote(params string[] parts)
        {
            var sb = new StringBuilder();
            foreach (var part in parts)
            {
                if (sb.Length > 0) sb.Append(' ');
                if (string.IsNullOrEmpty(part)) { sb.Append("\"\""); continue; }
                bool needs = part.IndexOfAny(new[] { ' ', '"', '&', '\t' }) >= 0;
                if (!needs) { sb.Append(part); continue; }
                sb.Append('"');
                int bs = 0;
                foreach (char c in part)
                {
                    if (c == '\\') { bs++; continue; }
                    if (c == '"') { sb.Append('\\', bs * 2 + 1).Append('"'); bs = 0; }
                    else { if (bs > 0) { sb.Append('\\', bs); bs = 0; } sb.Append(c); }
                }
                if (bs > 0) sb.Append('\\', bs * 2);
                sb.Append('"');
            }
            return sb.ToString();
        }

        internal void CancelAll()
        {
            List<Process> list;
            lock (_lock)
            {
                list = new List<Process>(_activeProcs);
                _activeProcs.Clear();
            }
            foreach (var p in list)
            {
                try { if (!p.HasExited) p.Kill(); } catch { }
            }
        }

        public void Dispose()
        {
            _disposed = true;
            try { Application.quitting -= CancelAll; } catch { }
            CancelAll();
            lock (_lock) _jobs.Clear();
        }
    }
}
