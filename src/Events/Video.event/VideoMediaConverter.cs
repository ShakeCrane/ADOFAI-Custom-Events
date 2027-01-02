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
    /// Resource bounds: at most MaxConcurrentFfmpeg conversions run at once process-wide with a bounded
    /// wait queue that rejects overflow, completed jobs are reclaimed from the dedupe map, the on-disk
    /// cache is trimmed by count/bytes LRU with stale temp-file sweeping, and ffmpeg.exe is only ever
    /// resolved from absolute entries of the system PATH (never from a chart or package cache folder).
    /// </summary>
    internal sealed class VideoMediaConverter : IDisposable
    {
        internal const int MaxConcurrentFfmpeg = 2;
        internal const int MaxQueuedConversions = 16;
        internal const int QueueTimeoutMs = 60000;
        internal const int MaxCacheEntries = 64;
        internal const long MaxCacheBytes = 256L * 1024 * 1024;
        internal const long StaleTempAgeMs = 60L * 60L * 1000L;

        private static readonly SemaphoreSlim FfmpegSlots = new SemaphoreSlim(MaxConcurrentFfmpeg, MaxConcurrentFfmpeg);
        private static int _queuedConversions;
        private static int _activeConversions;

        // Test seam only: lets headless policy tests simulate an ffmpeg invocation without spawning a
        // process. Production code never assigns it.
        internal Func<string, string, bool> TestProcessRunner = null;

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
        private readonly CancellationTokenSource _disposeCts = new CancellationTokenSource();
        private volatile bool _disposed;
        private string _ffmpegPath;

        internal VideoMediaConverter(IPackageContext pkg)
        {
            _pkg = pkg;
            try { Application.quitting += CancelAll; } catch { }
        }

        internal static int ActiveConversions => Volatile.Read(ref _activeConversions);
        internal static int QueuedConversions => Volatile.Read(ref _queuedConversions);
        internal int TrackedJobs { get { lock (_lock) return _jobs.Count; } }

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
            if (_disposed) return FailedState("converter disposed");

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
                if (_disposed) return FailedState("converter disposed");
                if (_jobs.TryGetValue(key, out var existing))
                {
                    // Allow retry after failure (e.g. user installed FFmpeg or unlocked file) instead of caching failure forever.
                    if (!(existing.Done && existing.Failed)) return existing;
                    _jobs.Remove(key);
                }
                var job = new ConversionState();
                _jobs[key] = job;
                ThreadPool.QueueUserWorkItem(_ => RunConversion(sourcePath, forceTranscode, key, job));
                return job;
            }
        }

        private static ConversionState FailedState(string error) =>
            new ConversionState { Failed = true, Error = error, Done = true };

        private void RunConversion(string sourcePath, bool forceTranscode, string key, ConversionState job)
        {
            bool completed = false;
            try
            {
                if (_disposed) { Fail(key, job, "converter disposed"); completed = true; return; }
                string cacheDir = _pkg.CacheDirectory;
                if (string.IsNullOrEmpty(cacheDir) || _disposed) { Fail(key, job, "converter disposed"); completed = true; return; }
                Directory.CreateDirectory(cacheDir);
                SweepStaleTempFiles(cacheDir);
                string hash = ComputeFingerprint(sourcePath, forceTranscode);
                string target = Path.Combine(cacheDir, hash + ".mp4");
                if (File.Exists(target) && new FileInfo(target).Length > 1024)
                {
                    Touch(target);
                    Complete(key, job, target);
                    completed = true;
                    return;
                }

                string ffmpeg = FindFfmpeg();
                if (string.IsNullOrEmpty(ffmpeg))
                {
                    Fail(key, job, "ffmpeg not found on system PATH");
                    completed = true;
                    return;
                }

                string tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp.mp4";
                try
                {
                    string failure = null;
                    bool ok = false;
                    if (!forceTranscode && !_disposed)
                    {
                        // Fast lossless remux first
                        string remuxArgs = Quote("-nostdin", "-y", "-v", "error", "-i", sourcePath, "-c", "copy", "-movflags", "+faststart", tmp);
                        ok = RunFfmpeg(ffmpeg, remuxArgs, out failure) && File.Exists(tmp) && new FileInfo(tmp).Length > 1024;
                        if (ok) failure = null;
                    }
                    if (!ok && !_disposed)
                    {
                        if (File.Exists(tmp)) try { File.Delete(tmp); } catch { }
                        string transcodeArgs = Quote(
                            "-nostdin", "-y", "-v", "error", "-i", sourcePath,
                            "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p",
                            "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", tmp);
                        string transcodeFailure;
                        if (RunFfmpeg(ffmpeg, transcodeArgs, out transcodeFailure) && File.Exists(tmp) && new FileInfo(tmp).Length > 1024)
                        {
                            ok = true;
                            failure = null;
                        }
                        else if (!string.IsNullOrEmpty(transcodeFailure))
                        {
                            failure = transcodeFailure;
                        }
                    }

                    if (!ok || _disposed)
                    {
                        Fail(key, job, _disposed
                            ? "conversion cancelled"
                            : ("ffmpeg conversion failed for " + Path.GetFileName(sourcePath) +
                               (string.IsNullOrEmpty(failure) ? "" : ": " + failure)));
                        completed = true;
                        return;
                    }

                    if (File.Exists(target)) File.Replace(tmp, target, null);
                    else File.Move(tmp, target);
                    Touch(target);
                    EnforceCacheBudget(cacheDir, target);
                    Complete(key, job, target);
                    completed = true;
                }
                finally
                {
                    if (File.Exists(tmp)) try { File.Delete(tmp); } catch { }
                }
            }
            catch (Exception e)
            {
                Fail(key, job, e.Message);
                completed = true;
            }
            finally
            {
                if (!completed) Fail(key, job, "conversion aborted");
                // Defensive: Complete/Fail already released the job before publishing Done.
                ReleaseJob(key, job);
            }
        }

        // Successful and failed jobs are both reclaimed from the dedupe map BEFORE Done becomes
        // visible; callers that already hold the ConversionState keep observing its final fields.
        private void Complete(string key, ConversionState job, string targetPath)
        {
            ReleaseJob(key, job);
            job.TargetPath = targetPath;
            job.Error = null;
            job.Failed = false;
            job.Done = true;
        }

        private void Fail(string key, ConversionState job, string error)
        {
            ReleaseJob(key, job);
            job.Error = error ?? "conversion failed";
            job.Failed = true;
            job.Done = true;
        }

        private void ReleaseJob(string key, ConversionState job)
        {
            lock (_lock)
            {
                if (_jobs.TryGetValue(key, out var current) && ReferenceEquals(current, job)) _jobs.Remove(key);
            }
        }

        private static bool TryEnterFfmpegSlot(out string error) => TryEnterFfmpegSlot(CancellationToken.None, out error);

        private static bool TryEnterFfmpegSlot(CancellationToken cancelToken, out string error)
        {
            error = null;
            if (cancelToken.IsCancellationRequested)
            {
                error = "converter disposed";
                return false;
            }
            if (FfmpegSlots.Wait(0))
            {
                Interlocked.Increment(ref _activeConversions);
                return true;
            }
            int waiting = Interlocked.Increment(ref _queuedConversions);
            if (waiting > MaxQueuedConversions)
            {
                Interlocked.Decrement(ref _queuedConversions);
                error = "ffmpeg queue full (" + MaxQueuedConversions + " conversions already waiting)";
                return false;
            }
            try
            {
                if (!FfmpegSlots.Wait(QueueTimeoutMs, cancelToken))
                {
                    error = "ffmpeg queue wait timed out after " + QueueTimeoutMs + "ms";
                    return false;
                }
                Interlocked.Increment(ref _activeConversions);
                return true;
            }
            catch (OperationCanceledException)
            {
                error = "converter disposed";
                return false;
            }
            catch (ObjectDisposedException)
            {
                error = "ffmpeg gate unavailable";
                return false;
            }
            finally
            {
                Interlocked.Decrement(ref _queuedConversions);
            }
        }

        private static void LeaveFfmpegSlot()
        {
            Interlocked.Decrement(ref _activeConversions);
            FfmpegSlots.Release();
        }

        // Internal test hooks for the process-wide concurrency gate.
        internal static bool TryAcquireFfmpegSlotForTests(out string error) => TryEnterFfmpegSlot(out error);
        internal static void ReleaseFfmpegSlotForTests() => LeaveFfmpegSlot();

        private bool RunFfmpeg(string ffmpeg, string args, out string error)
        {
            error = null;
            if (_disposed) { error = "converter disposed"; return false; }
            CancellationToken ct;
            try { ct = _disposeCts.Token; }
            catch (ObjectDisposedException) { error = "converter disposed"; return false; }
            if (!TryEnterFfmpegSlot(ct, out error)) return false;
            try
            {
                if (_disposed) { error = "converter disposed"; return false; }
                var runner = TestProcessRunner;
                if (runner != null) return runner(ffmpeg, args);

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
                    if (!proc.Start()) { error = "ffmpeg failed to start"; return false; }
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    lock (_lock)
                    {
                        if (_disposed)
                        {
                            try { if (!proc.HasExited) proc.Kill(); } catch { }
                            error = "converter disposed";
                            return false;
                        }
                        _activeProcs.Add(proc);
                    }

                    if (!proc.WaitForExit(180000)) { error = "ffmpeg timed out after 180000ms"; return false; }
                    if (_disposed) { error = "converter disposed"; return false; }
                    if (!proc.HasExited) { error = "ffmpeg did not exit"; return false; }
                    if (proc.ExitCode != 0) { error = "ffmpeg exit code " + proc.ExitCode; return false; }
                    return true;
                }
                catch (Exception e)
                {
                    error = e.Message;
                    return false;
                }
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
            finally
            {
                LeaveFfmpegSlot();
            }
        }

        internal static bool IsTrustedAbsoluteDirectory(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                if (dir.Length < 3) return false;
                char drive = dir[0];
                bool isAsciiLetter = (drive >= 'A' && drive <= 'Z') || (drive >= 'a' && drive <= 'z');
                return isAsciiLetter && dir[1] == ':' && (dir[2] == '\\' || dir[2] == '/');
            }
            return dir[0] == '/';
        }

        internal string FindFfmpeg()
        {
            if (!string.IsNullOrEmpty(_ffmpegPath) && File.Exists(_ffmpegPath)) return _ffmpegPath;

            // Security: NEVER execute an ffmpeg.exe dropped inside a chart directory or the package
            // cache! Only fully qualified local absolute entries of the system PATH are trusted
            // (rejecting relative, drive-relative, and UNC/device paths on Windows).
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string raw in pathEnv.Split(Path.PathSeparator))
            {
                string dir = raw == null ? "" : raw.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    if (!IsTrustedAbsoluteDirectory(dir)) continue;
                    string p = Path.Combine(dir, "ffmpeg.exe");
                    if (File.Exists(p)) return _ffmpegPath = p;
                }
                catch { }
            }
            return null;
        }

        private static bool IsCacheFileName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length != 36 || !name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                return false;
            for (int i = 0; i < 32; i++)
            {
                char c = name[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return false;
            }
            return true;
        }

        private static void Touch(string path)
        {
            try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch { }
        }

        // Deletes temp files left behind by crashed/older runs; fresh temp files of concurrent
        // conversions are younger than StaleTempAgeMs and are never touched.
        private void SweepStaleTempFiles(string cacheDir)
        {
            try
            {
                long cutoff = DateTime.UtcNow.Ticks - TimeSpan.FromMilliseconds(StaleTempAgeMs).Ticks;
                foreach (string file in Directory.GetFiles(cacheDir, "*.tmp.mp4"))
                {
                    try
                    {
                        var fi = new FileInfo(file);
                        if (fi.LastWriteTimeUtc.Ticks < cutoff) fi.Delete();
                    }
                    catch { }
                }
            }
            catch { }
        }

        // LRU trim of converted outputs (32-hex-name .mp4 files only) by count and total bytes.
        private void EnforceCacheBudget(string cacheDir, string protectedTarget)
        {
            try
            {
                var candidates = new List<FileInfo>();
                long total = 0;
                foreach (string file in Directory.GetFiles(cacheDir, "*.mp4"))
                {
                    if (!IsCacheFileName(Path.GetFileName(file))) continue;
                    var fi = new FileInfo(file);
                    if (!fi.Exists) continue;
                    total += fi.Length;
                    candidates.Add(fi);
                }
                int count = candidates.Count;
                if (count <= MaxCacheEntries && total <= MaxCacheBytes) return;

                candidates.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
                string protectedFull = null;
                try { protectedFull = Path.GetFullPath(protectedTarget); } catch { }
                foreach (var fi in candidates)
                {
                    if (count <= MaxCacheEntries && total <= MaxCacheBytes) break;
                    string full;
                    try { full = Path.GetFullPath(fi.FullName); } catch { continue; }
                    if (protectedFull != null && string.Equals(full, protectedFull, StringComparison.OrdinalIgnoreCase)) continue;
                    long length = 0;
                    try { length = fi.Length; fi.Delete(); } catch { continue; }
                    total -= length;
                    count--;
                    try { _pkg.Log?.Info($"video cache evicted {fi.Name} ({length} bytes)"); } catch { }
                }
            }
            catch { }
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
            try { _disposeCts.Cancel(); } catch { }
            try { Application.quitting -= CancelAll; } catch { }
            CancelAll();
            lock (_lock) _jobs.Clear();
            try { _disposeCts.Dispose(); } catch { }
        }
    }
}
