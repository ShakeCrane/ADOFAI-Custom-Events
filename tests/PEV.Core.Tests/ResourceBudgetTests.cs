using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using PEV.Contracts.Lifecycle;
using PEV.Contracts.Packages;
using PEV.Runtime;

namespace PEV.Core.Tests
{
    /// <summary>
    /// Resource-budget regressions: process-wide ScriptSandbox CPU/memory budgets and the
    /// ColorGrading / Video / NoiseField module limits. Event module policies are exercised
    /// through the already-built runtime/*.Module.dll (the test project has no compile-time
    /// reference to event modules); tests report SKIP with the missing path if a module has
    /// not been built.
    /// </summary>
    internal static partial class Program
    {
        private static void RunResourceBudgetTests()
        {
            Test("Budget_ScriptSandbox_NormalMultiEngine_NotMisKilled", TestScriptNormalEnginesUnderBudget);
            Test("Budget_ScriptSandbox_AggregateMemory_IsolatesExcessEngine", TestScriptAggregateMemoryBudget);
            Test("Budget_ScriptSandbox_AggregateCpu_IsolatesOffender", TestScriptAggregateCpuBudget);
            Test("Budget_ScriptSandbox_EditorPlaytestHandoff_NoDoubleCount", TestScriptEditorPlaytestHandoffNoDoubleCount);
            Test("Budget_ScriptSandbox_CompileHeadroom_And_ReservedBytes", TestScriptCompileHeadroomAndReservedBytes);

            TestModule("Budget_ColorGrading_LutReadLimit_RejectsOversizeBeforeParse", "ColorGrading.event", "ColorGrading.Module.dll", asm =>
            {
                var moduleType = asm.GetType("PEV.Events.ColorGrading.ColorGradingModule", true);
                Assert(Constant<int>(moduleType, "MaxLutFileBytes") == 16 * 1024 * 1024, "MaxLutFileBytes constant");
                Assert(Constant<int>(moduleType, "MaxActiveLayers") == 8, "MaxActiveLayers constant");
                string dir = CreateTempDir("pev-cg-");
                object module = null;
                try
                {
                    var context = new RecordingPackageContext { PackageId = "test.cg.limit", ChartDirectory = dir };
                    string huge = Path.Combine(dir, "huge.cube");
                    using (var fs = new FileStream(huge, FileMode.CreateNew, FileAccess.Write))
                        fs.SetLength(16L * 1024 * 1024 + 1);
                    module = Activator.CreateInstance(moduleType, true);
                    moduleType.GetField("_pkg", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(module, context);
                    var loadLut = moduleType.GetMethod("LoadLut", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    object result = loadLut.Invoke(module, new object[] { null, "huge.cube" });
                    Assert(result == null, "oversized LUT must not be loaded");
                    Assert(context.Recorder.WarningsText.Contains("read limit"), "oversized LUT rejection must be logged: " + context.Recorder.WarningsText);

                    // A small file with an unknown/oversized declared size still goes through the parser.
                    string small = Path.Combine(dir, "small.cube");
                    File.WriteAllText(small, "LUT_3D_SIZE 2\n0 0 0\n");
                    context.Recorder.Warnings.Clear();
                    Assert(loadLut.Invoke(module, new object[] { null, "small.cube" }) == null, "incomplete LUT must not load");
                    Assert(!context.Recorder.WarningsText.Contains("read limit"), "small LUT must not trip the read limit");
                }
                finally
                {
                    try { moduleType.GetMethod("Dispose").Invoke(module, null); } catch { }
                    DeleteTempDir(dir);
                }
            });

            TestModule("Budget_ColorGrading_LutCachePolicy_CountByteAndLru", "ColorGrading.event", "ColorGrading.Module.dll", asm =>
            {
                var moduleType = asm.GetType("PEV.Events.ColorGrading.ColorGradingModule", true);
                var policyType = moduleType.GetNestedType("LutCachePolicy", BindingFlags.NonPublic);
                Assert(policyType != null, "LutCachePolicy type missing");
                Assert(Constant<int>(policyType, "MaxEntries") == 8, "cache entry cap");
                Assert(Constant<long>(policyType, "MaxEstimatedBytes") == 12L * 1024 * 1024, "cache byte cap");
                var estimate = policyType.GetMethod("EstimateBytes", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                Assert((long)estimate.Invoke(null, new object[] { true, 64 }) == 64L * 64 * 64 * 8, "3D 64^3 RGBAHalf estimate");
                Assert((long)estimate.Invoke(null, new object[] { false, 4096 }) == 4096L * 8, "1D 4096 RGBAHalf estimate");

                object policy = Activator.CreateInstance(policyType, true);
                var store = policyType.GetMethod("Store", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                var tryGet = policyType.GetMethod("TryGet", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                var clear = policyType.GetMethod("Clear", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                var countProp = policyType.GetProperty("Count", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                var bytesProp = policyType.GetProperty("EstimatedBytes", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                Func<object, string, bool> Touch = (p, key) =>
                {
                    var args = new object[] { key, null, 0L };
                    return (bool)tryGet.Invoke(p, args);
                };
                Func<object, string, long, List<string>, bool> Store = (p, key, bytes, evicted) =>
                    // null payload: headless accounting test, no UnityEngine textures are constructed.
                    (bool)store.Invoke(p, new object[] { key, null, 0L, bytes, evicted });

                // Entry-count cap with LRU order: touching key0 keeps it, so key1 is evicted next.
                for (int i = 0; i < 8; i++)
                    Assert(Store(policy, "k" + i, 1024L * 1024, new List<string>()), "store within entry cap");
                Assert((int)countProp.GetValue(policy) == 8 && (long)bytesProp.GetValue(policy) == 8L * 1024 * 1024, "cache accounting after 8 entries");
                Assert(Touch(policy, "k0") && Touch(policy, "k2"), "cache hits must be observable");
                var evicted = new List<string>();
                Assert(Store(policy, "k8", 1024L * 1024, evicted), "9th entry must evict one LRU entry");
                Assert(evicted.Count == 1 && evicted[0] == "k1", "LRU victim must be the least recently used entry, got: " + string.Join(",", evicted));
                Assert((int)countProp.GetValue(policy) == 8, "entry cap exceeded");

                // Byte cap: 5MB + 5MB = 10MB, a third 5MB entry evicts the oldest until it fits.
                clear.Invoke(policy, null);
                Assert(Store(policy, "b0", 5L * 1024 * 1024, new List<string>()), "b0");
                Assert(Store(policy, "b1", 5L * 1024 * 1024, new List<string>()), "b1");
                Touch(policy, "b0"); // b1 is now least recently used
                evicted.Clear();
                Assert(Store(policy, "b2", 5L * 1024 * 1024, evicted), "b2 must evict to fit the byte budget");
                Assert(evicted.Count == 1 && evicted[0] == "b1", "byte-budget LRU victim, got: " + string.Join(",", evicted));
                Assert((long)bytesProp.GetValue(policy) == 10L * 1024 * 1024 && (int)countProp.GetValue(policy) == 2, "byte accounting after eviction");
                Assert(Touch(policy, "b0") && Touch(policy, "b2") && !Touch(policy, "b1"), "evicted entry still cached");

                // A single entry above the cache byte budget is refused without touching existing entries.
                evicted.Clear();
                Assert(!Store(policy, "huge", 12L * 1024 * 1024 + 1, evicted), "oversized single entry must be refused");
                Assert(evicted.Count == 0 && (long)bytesProp.GetValue(policy) == 10L * 1024 * 1024, "refused store changed the cache");
                clear.Invoke(policy, null);
                Assert((int)countProp.GetValue(policy) == 0 && (long)bytesProp.GetValue(policy) == 0, "clear must reset accounting");
            });

            TestModule("Budget_Video_Converter_FfmpegDiscovery_OnlyTrustedAbsolutePath", "Video.event", "Video.Module.dll", asm =>
            {
                var converterType = asm.GetType("PEV.Events.Video.VideoMediaConverter", true);
                string root = CreateTempDir("pev-video-path-");
                string cacheDir = Path.Combine(root, "cache"), chartDir = Path.Combine(root, "chart"), binDir = Path.Combine(root, "bin");
                Directory.CreateDirectory(cacheDir); Directory.CreateDirectory(chartDir); Directory.CreateDirectory(binDir);
                string originalPath = Environment.GetEnvironmentVariable("PATH");
                object converter = null;
                try
                {
                    string cacheFfmpeg = Path.Combine(cacheDir, "ffmpeg.exe");
                    string chartFfmpeg = Path.Combine(chartDir, "ffmpeg.exe");
                    string pathFfmpeg = Path.Combine(binDir, "ffmpeg.exe");
                    File.WriteAllBytes(cacheFfmpeg, new byte[] { 1 });
                    File.WriteAllBytes(chartFfmpeg, new byte[] { 1 });
                    File.WriteAllBytes(pathFfmpeg, new byte[] { 1 });
                    var context = new RecordingPackageContext { PackageId = "test.video.path", CacheDirectory = cacheDir, ChartDirectory = chartDir };
                    converter = Activator.CreateInstance(converterType, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                        null, new object[] { context }, null);
                    var find = converterType.GetMethod("FindFfmpeg", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

                    // Chart dir and a relative PATH entry next to the game cwd must never be used; a package-cache drop is ignored too.
                    Environment.SetEnvironmentVariable("PATH", "." + Path.PathSeparator + "chart", EnvironmentVariableTarget.Process);
                    Assert(find.Invoke(converter, null) == null, "ffmpeg.exe from chart/package-cache/relative PATH must not be discovered");

                    // Only an absolute trusted PATH entry is accepted, even when the cache has its own ffmpeg.exe.
                    Environment.SetEnvironmentVariable("PATH", root + Path.PathSeparator + binDir, EnvironmentVariableTarget.Process);
                    string found = (string)find.Invoke(converter, null);
                    Assert(string.Equals(found, pathFfmpeg, StringComparison.OrdinalIgnoreCase),
                        "ffmpeg must resolve to the trusted PATH entry, got: " + (found ?? "<null>") +
                        " | path=" + Environment.GetEnvironmentVariable("PATH") + " | exists=" + File.Exists(pathFfmpeg) + " | bin=" + binDir);
                }
                finally
                {
                    Environment.SetEnvironmentVariable("PATH", originalPath, EnvironmentVariableTarget.Process);
                    try { (converter as IDisposable)?.Dispose(); } catch { }
                    DeleteTempDir(root);
                }
            });

            TestModule("Budget_Video_Converter_RejectsUncDriveRelative_And_CancelOnDispose", "Video.event", "Video.Module.dll", asm =>
            {
                var converterType = asm.GetType("PEV.Events.Video.VideoMediaConverter", true);
                var isTrusted = converterType.GetMethod("IsTrustedAbsoluteDirectory", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                Assert(isTrusted != null, "IsTrustedAbsoluteDirectory method missing");
                string[] rejected = { "", "   ", ".", "chart", "\\bin", "/bin", "\\\\server\\share\\bin", "\\\\?\\C:\\bin", "C:relative", "1:\\bin" };
                foreach (var bad in rejected)
                    Assert(!(bool)isTrusted.Invoke(null, new object[] { bad }), "should reject untrusted dir: " + bad);
                foreach (var good in new[] { @"C:\ffmpeg\bin", "D:/tools/ffmpeg" })
                    Assert((bool)isTrusted.Invoke(null, new object[] { good }), "should accept local absolute dir: " + good);

                var acquire = converterType.GetMethod("TryAcquireFfmpegSlotForTests", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var release = converterType.GetMethod("ReleaseFfmpegSlotForTests", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var queuedProp = converterType.GetProperty("QueuedConversions", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                int maxConcurrent = Constant<int>(converterType, "MaxConcurrentFfmpeg");

                string root = CreateTempDir("pev-video-cancel-");
                string binDir = Path.Combine(root, "bin");
                string cacheDir = Path.Combine(root, "cache");
                Directory.CreateDirectory(binDir);
                Directory.CreateDirectory(cacheDir);
                string originalPath = Environment.GetEnvironmentVariable("PATH");
                object converter = null;
                int held = 0;
                try
                {
                    File.WriteAllBytes(Path.Combine(binDir, "ffmpeg.exe"), new byte[] { 1 });
                    string source = Path.Combine(root, "clip.mkv");
                    File.WriteAllBytes(source, new byte[2048]);
                    Environment.SetEnvironmentVariable("PATH", binDir, EnvironmentVariableTarget.Process);

                    for (int i = 0; i < maxConcurrent; i++)
                    {
                        var args = new object[] { null };
                        Assert((bool)acquire.Invoke(null, args), "expected free ffmpeg slot " + i);
                        held++;
                    }

                    var context = new RecordingPackageContext { PackageId = "test.video.cancel", CacheDirectory = cacheDir, ChartDirectory = root };
                    converter = Activator.CreateInstance(converterType, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                        null, new object[] { context }, null);
                    converterType.GetField("TestProcessRunner", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                        .SetValue(converter, (Func<string, string, bool>)((_, __) => true));

                    var ensure = converterType.GetMethod("EnsureConverted", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    object job = ensure.Invoke(converter, new object[] { source, false });

                    var waitQueued = Stopwatch.StartNew();
                    while ((int)queuedProp.GetValue(null) < 1 && waitQueued.ElapsedMilliseconds < 2000) Thread.Sleep(10);
                    Assert((int)queuedProp.GetValue(null) == 1, "conversion should be waiting on the full ffmpeg gate");

                    var cancelSw = Stopwatch.StartNew();
                    ((IDisposable)converter).Dispose();
                    converter = null;

                    var doneField = job.GetType().GetField("Done");
                    while (!(bool)doneField.GetValue(job) && cancelSw.ElapsedMilliseconds < 2000) Thread.Sleep(10);
                    Assert((bool)doneField.GetValue(job), $"disposed converter stayed queued for {cancelSw.ElapsedMilliseconds}ms");
                    Assert((int)queuedProp.GetValue(null) == 0, "queued conversion counter did not return to 0");
                    string err = Convert.ToString(job.GetType().GetField("Error").GetValue(job));
                    Assert((bool)job.GetType().GetField("Failed").GetValue(job), "cancelled job must report Failed=true");
                    Assert(err != null && (err.Contains("disposed") || err.Contains("cancelled")), "unexpected cancel error: " + err);
                }
                finally
                {
                    Environment.SetEnvironmentVariable("PATH", originalPath, EnvironmentVariableTarget.Process);
                    try { (converter as IDisposable)?.Dispose(); } catch { }
                    while (held > 0) { release.Invoke(null, null); held--; }
                    DeleteTempDir(root);
                }
            });

            TestModule("Budget_Video_Converter_GlobalFfmpegGate_ConcurrencyQueueReject", "Video.event", "Video.Module.dll", asm =>
            {
                var converterType = asm.GetType("PEV.Events.Video.VideoMediaConverter", true);
                int maxConcurrent = Constant<int>(converterType, "MaxConcurrentFfmpeg");
                int maxQueued = Constant<int>(converterType, "MaxQueuedConversions");
                Assert(maxConcurrent == 2 && maxQueued == 16, "ffmpeg gate constants");
                var acquire = converterType.GetMethod("TryAcquireFfmpegSlotForTests", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var release = converterType.GetMethod("ReleaseFfmpegSlotForTests", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var activeProp = converterType.GetProperty("ActiveConversions", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var queuedProp = converterType.GetProperty("QueuedConversions", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                Func<string> Acquire = () =>
                {
                    var args = new object[] { null };
                    bool ok = (bool)acquire.Invoke(null, args);
                    return ok ? null : (string)args[0];
                };
                Action Release = () => release.Invoke(null, null);
                int Active() => (int)activeProp.GetValue(null);
                int Queued() => (int)queuedProp.GetValue(null);

                int held = 0;
                var waiters = new List<Thread>();
                int waitersAcquired = 0;
                try
                {
                    for (int i = 0; i < maxConcurrent; i++)
                    {
                        Assert(Acquire() == null, "free ffmpeg slot must be granted");
                        held++;
                    }
                    Assert(Active() == maxConcurrent, "active conversions must equal the concurrency cap");
                    // Fill the bounded wait queue with threads that release their slot immediately once granted.
                    for (int i = 0; i < maxQueued; i++)
                    {
                        var t = new Thread(() =>
                        {
                            if (Acquire() == null)
                            {
                                Interlocked.Increment(ref waitersAcquired);
                                Release();
                            }
                        }) { IsBackground = true };
                        t.Start();
                        waiters.Add(t);
                    }
                    var sw = Stopwatch.StartNew();
                    while (Queued() < maxQueued && sw.ElapsedMilliseconds < 5000) Thread.Sleep(5);
                    Assert(Queued() == maxQueued, "wait queue did not fill: queued=" + Queued());
                    // One more conversion must be rejected immediately rather than queued or run.
                    var rejectWatch = Stopwatch.StartNew();
                    string error = Acquire();
                    rejectWatch.Stop();
                    Assert(error != null && error.Contains("queue full"), "overflow conversion must be rejected with a queue-full error, got: " + (error ?? "<granted>"));
                    Assert(rejectWatch.ElapsedMilliseconds < 1000, "queue overflow rejection must not block");
                    Assert(Active() == maxConcurrent && Queued() == maxQueued, "rejected conversion changed gate accounting");

                    // Releasing the two active slots drains the queue; every waiter eventually runs and releases.
                    Release(); held--;
                    Release(); held--;
                    sw.Restart();
                    while (waitersAcquired < maxQueued && sw.ElapsedMilliseconds < 10000) Thread.Sleep(5);
                    Assert(waitersAcquired == maxQueued, "queued conversions did not drain after releasing slots: " + waitersAcquired);
                    foreach (var t in waiters) t.Join(5000);
                    sw.Restart();
                    while (Active() != 0 && sw.ElapsedMilliseconds < 5000) Thread.Sleep(5);
                    Assert(Active() == 0 && Queued() == 0, "gate accounting leaked after draining: active=" + Active() + " queued=" + Queued());
                }
                finally
                {
                    while (held-- > 0) Release();
                    foreach (var t in waiters) t.Join(1000);
                }
            });

            TestModule("Budget_Video_Converter_SuccessReclaimsJob_CleansTmp_LruEvictsCache", "Video.event", "Video.Module.dll", asm =>
            {
                var converterType = asm.GetType("PEV.Events.Video.VideoMediaConverter", true);
                Assert(Constant<int>(converterType, "MaxCacheEntries") == 64, "cache entry cap constant");
                Assert(Constant<long>(converterType, "MaxCacheBytes") == 256L * 1024 * 1024, "cache byte cap constant");
                string root = CreateTempDir("pev-video-conv-");
                string cacheDir = Path.Combine(root, "cache");
                Directory.CreateDirectory(cacheDir);
                object converter = null;
                try
                {
                    var context = new RecordingPackageContext { PackageId = "test.video.conv", CacheDirectory = cacheDir, ChartDirectory = root };
                    converter = Activator.CreateInstance(converterType, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                        null, new object[] { context }, null);
                    string ffmpeg = Path.Combine(root, "ffmpeg.exe");
                    File.WriteAllBytes(ffmpeg, new byte[] { 1 });
                    converterType.GetField("_ffmpegPath", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(converter, ffmpeg);

                    // Plant a stale temp file (must be swept), a fresh temp file (must be kept) and 64 old cache entries.
                    string stale = Path.Combine(cacheDir, "stale-run.tmp.mp4");
                    string fresh = Path.Combine(cacheDir, "fresh-run.tmp.mp4");
                    File.WriteAllBytes(stale, new byte[2048]);
                    File.WriteAllBytes(fresh, new byte[2048]);
                    File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddHours(-2));
                    var planted = new List<string>();
                    for (int i = 0; i < 64; i++)
                    {
                        string p = Path.Combine(cacheDir, i.ToString("x32") + ".mp4");
                        File.WriteAllBytes(p, new byte[2048]);
                        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(-(200 - i)));
                        planted.Add(p);
                    }

                    int runnerCalls = 0;
                    Func<string, string, bool> runner = (exe, args) =>
                    {
                        Interlocked.Increment(ref runnerCalls);
                        // Write the conversion's own temp output (the last argument after "+faststart").
                        int marker = args.LastIndexOf("+faststart", StringComparison.Ordinal);
                        if (marker < 0) return false;
                        string tmpPath = args.Substring(marker + "+faststart".Length).Trim();
                        if (tmpPath.Length >= 2 && tmpPath[0] == '"' && tmpPath[tmpPath.Length - 1] == '"')
                            tmpPath = tmpPath.Substring(1, tmpPath.Length - 2);
                        if (string.IsNullOrEmpty(tmpPath)) return false;
                        File.WriteAllBytes(tmpPath, new byte[2048]);
                        return true;
                    };
                    converterType.GetField("TestProcessRunner", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(converter, runner);

                    string source = Path.Combine(root, "clip.mkv");
                    File.WriteAllBytes(source, new byte[4096]);
                    var ensure = converterType.GetMethod("EnsureConverted", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    Func<string, bool, object> Ensure = (path, force) => ensure.Invoke(converter, new object[] { path, force });
                    Func<object, bool> WaitDone = job =>
                    {
                        var doneField = job.GetType().GetField("Done");
                        var sw = Stopwatch.StartNew();
                        while (!(bool)doneField.GetValue(job) && sw.ElapsedMilliseconds < 10000) Thread.Sleep(5);
                        return (bool)doneField.GetValue(job);
                    };
                    Func<object, string, string> Field = (job, name) => Convert.ToString(job.GetType().GetField(name).GetValue(job));

                    object first = Ensure(source, false);
                    Assert(WaitDone(first), "conversion job did not finish in time");
                    Assert(string.Equals(Field(first, "Failed"), "False", StringComparison.OrdinalIgnoreCase),
                        "conversion failed: " + Field(first, "Error"));
                    string target = Field(first, "TargetPath");
                    Assert(!string.IsNullOrEmpty(target) && File.Exists(target) && new FileInfo(target).Length == 2048, "converted target missing");
                    Assert(Field(first, "Error") == null || Field(first, "Error") == "", "successful job must not carry an error");
                    Assert(runnerCalls == 1, "remux should succeed with a single ffmpeg run, calls=" + runnerCalls);
                    Assert((int)converterType.GetProperty("TrackedJobs", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(converter) == 0,
                        "successful job must be reclaimed from the dedupe map");
                    Assert(!File.Exists(stale), "stale *.tmp.mp4 must be swept on conversion");
                    Assert(File.Exists(fresh), "fresh temp file of another run must not be swept");
                    bool leftoverTmp = false;
                    foreach (var f in Directory.GetFiles(cacheDir, "*.tmp.mp4")) if (f != fresh) leftoverTmp = true;
                    Assert(!leftoverTmp, "conversion temp file leaked");

                    // LRU cache: planting 64 entries + the new target must evict the oldest planted entry.
                    int cacheFiles = 0;
                    foreach (var f in Directory.GetFiles(cacheDir, "*.mp4"))
                    {
                        string n = Path.GetFileName(f);
                        if (n.Length == 36 && n.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) cacheFiles++;
                    }
                    Assert(cacheFiles == 64, "cache must stay at the 64-entry cap, found " + cacheFiles);
                    Assert(!File.Exists(planted[0]), "least recently used cache entry must be evicted");
                    Assert(File.Exists(target) && File.Exists(planted[63]), "new/latest cache entries must survive");
                    Assert(context.Recorder.Infos.Exists(m => m.Contains("video cache evicted")), "cache eviction should be logged");

                    // A second request for the same source reuses the completed cache file without running ffmpeg.
                    object second = Ensure(source, false);
                    Assert(WaitDone(second), "cache-hit job did not finish");
                    Assert(string.Equals(Field(second, "Failed"), "False", StringComparison.OrdinalIgnoreCase), "cache hit failed: " + Field(second, "Error"));
                    Assert(string.Equals(Field(second, "TargetPath"), target, StringComparison.OrdinalIgnoreCase), "cache hit target mismatch");
                    Assert(runnerCalls == 1, "cache hit must not invoke ffmpeg again");
                    Assert((int)converterType.GetProperty("TrackedJobs", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(converter) == 0,
                        "cache-hit job must be reclaimed from the dedupe map");
                    Assert(converterType.GetProperty("ActiveConversions", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).GetValue(null) is int active && active == 0,
                        "ffmpeg gate must be released after conversion");
                }
                finally
                {
                    try { (converter as IDisposable)?.Dispose(); } catch { }
                    DeleteTempDir(root);
                }
            });

            TestModule("Budget_Video_RenderTexture_PixelsInstancesBytes", "Video.event", "Video.Module.dll", asm =>
            {
                var moduleType = asm.GetType("PEV.Events.Video.VideoModule", true);
                Assert(Constant<int>(moduleType, "MaxRenderTexturePixels") == 3840 * 2160, "RT pixel constant");
                Assert(Constant<int>(moduleType, "MaxRenderTextureInstances") == 8, "RT instance constant");
                Assert(Constant<long>(moduleType, "MaxRenderTextureBytes") == 128L * 1024 * 1024, "RT byte constant");
                Assert(Constant<int>(moduleType, "MaxVideoEntriesPerSession") == 16, "video instance constant");
                var fit = moduleType.GetMethod("FitRenderTextureSize", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                Action<int, int> CheckFit = (w, h) =>
                {
                    var args = new object[] { w, h, 0, 0 };
                    fit.Invoke(null, args);
                    int fw = (int)args[2], fh = (int)args[3];
                    Assert(fw >= 16 && fh >= 16, "fitted RT below 16px");
                    Assert((long)fw * fh <= 3840L * 2160, $"fitted RT {fw}x{fh} exceeds the pixel budget");
                };
                var unchanged = new object[] { 1920, 1080, 0, 0 };
                fit.Invoke(null, unchanged);
                Assert((int)unchanged[2] == 1920 && (int)unchanged[3] == 1080, "1080p RT must not be altered");
                var fourK = new object[] { 3840, 2160, 0, 0 };
                fit.Invoke(null, fourK);
                Assert((int)fourK[2] == 3840 && (int)fourK[3] == 2160, "4K RT fits the budget unchanged");
                CheckFit(7680, 4320); CheckFit(16384, 16384); CheckFit(8192, 1024);
                var eightK = new object[] { 7680, 4320, 0, 0 };
                fit.Invoke(null, eightK);
                Assert((int)eightK[2] == 3840 && (int)eightK[3] == 2160, "8K should downscale to 4K, got " + eightK[2] + "x" + eightK[3]);

                var budgetType = moduleType.GetNestedType("VideoRenderTextureBudget", BindingFlags.NonPublic | BindingFlags.Public);
                var reserve = budgetType.GetMethod("TryReserve", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var release = budgetType.GetMethod("Release", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var reset = budgetType.GetMethod("ResetForTests", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                Func<int, int, bool> Reserve = (w, h) => (bool)reserve.Invoke(null, new object[] { w, h });
                Action<int, int> Release = (w, h) => release.Invoke(null, new object[] { w, h });
                reset.Invoke(null, null);
                try
                {
                    for (int i = 0; i < 8; i++) Assert(Reserve(1920, 1080), "RT reservation within limits");
                    Assert(!Reserve(1920, 1080), "9th RT instance must be rejected");
                    Release(1920, 1080);
                    Assert(Reserve(1920, 1080), "released RT instance must be reusable");
                    reset.Invoke(null, null);
                    Assert(Reserve(3840, 2160) && Reserve(3840, 2160) && Reserve(3840, 2160) && Reserve(3840, 2160), "four 4K RTs fit the 128MB byte budget");
                    Assert(!Reserve(3840, 2160), "5th 4K RT exceeds the 128MB byte budget");
                    Release(3840, 2160);
                    Assert(Reserve(3840, 2160), "byte budget must recover after release");
                }
                finally { reset.Invoke(null, null); }
            });

            TestModule("Budget_Video_Converter_RealFfmpegRemux_WhenAvailable", "Video.event", "Video.Module.dll", asm =>
            {
                string ffmpegOnPath = FindExecutableOnPath("ffmpeg.exe");
                if (ffmpegOnPath == null)
                {
                    Console.WriteLine("      (no ffmpeg.exe on PATH; real-process remux verification skipped)");
                    return;
                }
                var converterType = asm.GetType("PEV.Events.Video.VideoMediaConverter", true);
                string root = CreateTempDir("pev-video-real-");
                object converter = null;
                try
                {
                    string source = Path.Combine(root, "in.mkv");
                    int exit;
                    using (var gen = new Process
                    {
                        StartInfo = new ProcessStartInfo
                        {
                            FileName = ffmpegOnPath,
                            Arguments = "-nostdin -y -v error -f lavfi -i testsrc=size=64x64:rate=10 -t 0.4 -c:v libx264 -preset ultrafast -pix_fmt yuv420p \"" + source + "\"",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardError = true,
                            RedirectStandardOutput = true
                        }
                    })
                    {
                        gen.OutputDataReceived += (_, __) => { };
                        gen.ErrorDataReceived += (_, __) => { };
                        Assert(gen.Start(), "could not start ffmpeg fixture generator");
                        gen.BeginOutputReadLine();
                        gen.BeginErrorReadLine();
                        Assert(gen.WaitForExit(30000), "ffmpeg fixture generation timed out");
                        gen.WaitForExit();
                        exit = gen.ExitCode;
                    }
                    Assert(exit == 0 && File.Exists(source) && new FileInfo(source).Length > 1024,
                        "could not generate a sample mkv (exit=" + exit + ")");

                    string cacheDir = Path.Combine(root, "cache");
                    Directory.CreateDirectory(cacheDir);
                    var context = new RecordingPackageContext { PackageId = "test.video.real", CacheDirectory = cacheDir, ChartDirectory = root };
                    converter = Activator.CreateInstance(converterType, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                        null, new object[] { context }, null);
                    var ensure = converterType.GetMethod("EnsureConverted", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                    object job = ensure.Invoke(converter, new object[] { source, false });
                    var doneField = job.GetType().GetField("Done");
                    var sw = Stopwatch.StartNew();
                    while (!(bool)doneField.GetValue(job) && sw.ElapsedMilliseconds < 60000) Thread.Sleep(10);
                    Assert((bool)doneField.GetValue(job), "real ffmpeg conversion did not finish in 60s");
                    string failed = Convert.ToString(job.GetType().GetField("Failed").GetValue(job));
                    string error = Convert.ToString(job.GetType().GetField("Error").GetValue(job));
                    string target = Convert.ToString(job.GetType().GetField("TargetPath").GetValue(job));
                    Assert(string.Equals(failed, "False", StringComparison.OrdinalIgnoreCase), "real ffmpeg conversion failed: " + error);
                    Assert(!string.IsNullOrEmpty(target) && File.Exists(target) && new FileInfo(target).Length > 1024, "real converted mp4 missing");
                    Assert((int)converterType.GetProperty("TrackedJobs", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(converter) == 0,
                        "real successful job must be reclaimed");
                    Assert(converterType.GetProperty("ActiveConversions", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).GetValue(null) is int active && active == 0,
                        "real ffmpeg gate must be released");
                    foreach (var f in Directory.GetFiles(cacheDir, "*.tmp.mp4")) Assert(false, "real conversion leaked temp file: " + Path.GetFileName(f));
                }
                finally
                {
                    try { (converter as IDisposable)?.Dispose(); } catch { }
                    DeleteTempDir(root);
                }
            });

            TestModule("Budget_NoiseField_GlobalLayersAndEstimatedRtBytes", "NoiseField.event", "NoiseField.Module.dll", asm =>
            {
                var moduleType = asm.GetType("PEV.Events.NoiseField.NoiseFieldModule", true);
                Assert(Constant<int>(moduleType, "MaxGlobalLayers") == 12, "global layer cap");
                Assert(Constant<long>(moduleType, "MaxGlobalRtBytes") == 256L * 1024 * 1024, "global RT byte cap");
                var budgetType = moduleType.GetNestedType("NoiseFieldRtBudget", BindingFlags.NonPublic);
                Assert(budgetType != null, "NoiseFieldRtBudget type missing");
                var estimate = budgetType.GetMethod("EstimateLayerBytes", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var acquire = budgetType.GetMethod("TryAcquireLayerSlot", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var replace = budgetType.GetMethod("TryReplaceReservation", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var reset = budgetType.GetMethod("ResetForTests", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var live = budgetType.GetProperty("LiveLayers", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                var reserved = budgetType.GetProperty("ReservedBytes", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                Func<int, int, int, bool, long> Estimate = (w, h, mask, colors) =>
                    (long)estimate.Invoke(null, new object[] { w, h, mask, colors });
                Func<bool> Acquire = () => (bool)acquire.Invoke(null, null);
                Func<long, long, bool> Replace = (cur, next) => (bool)replace.Invoke(null, new object[] { cur, next });

                Assert(Estimate(480, 270, 0, false) == 480L * 270 * 96, "base RT bytes per pixel");
                Assert(Estimate(480, 270, 2, false) == 480L * 270 * 104, "mask RT bytes per pixel");
                Assert(Estimate(480, 270, 3, true) == 480L * 270 * 116, "mask + color RT bytes per pixel");

                reset.Invoke(null, null);
                try
                {
                    for (int i = 0; i < 12; i++) Assert(Acquire(), "layer slot within the global cap");
                    Assert(!Acquire(), "13th global layer must be rejected");
                    Assert((int)live.GetValue(null) == 12, "rejected layer must not be counted");
                    reset.Invoke(null, null);

                    long max = 256L * 1024 * 1024;
                    Assert(Replace(0, Estimate(480, 270, 3, true)), "first 1080p layer fits");
                    long per = Estimate(480, 270, 3, true);
                    long total = per;
                    int accepted = 1;
                    while (Replace(total, total + per)) { total += per; accepted++; }
                    // 1080p layers (15,033,600 estimated bytes each) are bounded by the 256MB byte budget: 17 fit.
                    Assert(accepted == 17, "1080p layer byte budget should admit 17 layers, got " + accepted);
                    Assert((long)reserved.GetValue(null) == total && total <= max, "byte reservation accounting");
                    Assert(!Replace(total, total + per) && (long)reserved.GetValue(null) == total, "rejected reservation must leave the budget unchanged");
                    // Releasing a layer's reservation (current -> 0) must allow another one in.
                    Assert(Replace(total, total - per) && Replace(total - per, total), "reservation release/reuse");
                    reset.Invoke(null, null);

                    // Huge viewport (FitComputeResolution caps w*h at 1,048,576): only two layers fit the 256MB estimate.
                    long big = Estimate(2048, 512, 3, true);
                    Assert(big == 1048576L * 116, "1M-pixel estimate");
                    Assert(big * 2 <= max && big * 3 > max, "test expectations for huge viewport");
                    Assert(Replace(0, big) && Replace(big, big * 2), "two huge layers fit");
                    Assert(!Replace(big * 2, big * 3), "third huge layer must be rejected by the byte budget");
                    Assert((long)reserved.GetValue(null) == big * 2, "rejected huge layer changed accounting");
                }
                finally { reset.Invoke(null, null); }
            });
        }

        // ---- helpers ----------------------------------------------------------

        private static T Constant<T>(Type type, string name)
        {
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            Assert(field != null, "constant not found: " + type.FullName + "." + name);
            return (T)Convert.ChangeType(field.GetRawConstantValue(), typeof(T));
        }

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "src", "Events")) && Directory.Exists(Path.Combine(dir.FullName, "studio")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            return null;
        }

        private static void TestModule(string name, string eventDir, string dllName, Action<Assembly> body)
        {
            InitReflection();
            ResetCoreState();
            string repo = FindRepoRoot();
            string dll = repo == null ? null : Path.Combine(repo, "src", "Events", eventDir, "runtime", dllName);
            if (dll == null || !File.Exists(dll))
            {
                Console.WriteLine($"SKIP  {name}: event module not built ({dll ?? dllName}); build src/Events/{eventDir} first");
                return;
            }
            try
            {
                var asm = Assembly.LoadFrom(dll);
                body(asm);
                _passed++;
                Console.WriteLine($"PASS  {name}");
            }
            catch (Exception e)
            {
                _failed++;
                var inner = e is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : e;
                Console.WriteLine($"FAIL  {name}: {inner}");
            }
            finally
            {
                ResetCoreState();
            }
        }

        private static string CreateTempDir(string prefix)
        {
            string dir = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string FindExecutableOnPath(string exeName)
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string raw in pathEnv.Split(Path.PathSeparator))
            {
                string dir = raw == null ? "" : raw.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    if (!Path.IsPathRooted(dir)) continue;
                    string p = Path.Combine(dir, exeName);
                    if (File.Exists(p)) return p;
                }
                catch { }
            }
            return null;
        }

        private static void DeleteTempDir(string dir)
        {
            try { if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        private sealed class RecordingLogger : IPackageLogger
        {
            public readonly List<string> Infos = new List<string>();
            public readonly List<string> Warnings = new List<string>();
            public readonly List<string> Errors = new List<string>();
            public void Info(string message) { lock (Infos) Infos.Add(message ?? ""); }
            public void Warn(string message) { lock (Warnings) Warnings.Add(message ?? ""); }
            public void Error(string message, Exception exception = null)
            {
                lock (Errors) Errors.Add((message ?? "") + (exception != null ? " | " + exception.Message : ""));
            }
            public string WarningsText { get { lock (Warnings) return string.Join("\n", Warnings); } }
            public string ErrorsText { get { lock (Errors) return string.Join("\n", Errors); } }
        }

        private sealed class RecordingPackageContext : IPackageContext
        {
            public string PackageId { get; set; } = "test.resource";
            public string Version => "1.0.0";
            public string PackageFileName => PackageId + ".event";
            public string PackageFullPath => Path.Combine(Path.GetTempPath(), PackageFileName);
            public string AssemblySha256 => "";
            public string ChartDirectory { get; set; } = Path.GetTempPath();
            public string CacheDirectory { get; set; } = Path.GetTempPath();
            public IVirtualAssets Assets { get; set; }
            public IModSettings Settings { get; set; }
            public IPackageLogger Log { get; } = new RecordingLogger();
            public RecordingLogger Recorder => (RecordingLogger)Log;
            public string ResolveChartFile(string relativePath)
            {
                if (string.IsNullOrEmpty(relativePath) || string.IsNullOrEmpty(ChartDirectory)) return null;
                string candidate = Path.Combine(ChartDirectory, relativePath);
                return File.Exists(candidate) ? candidate : null;
            }
        }

        // ---- ScriptSandbox aggregate budgets ----------------------------------

        private static readonly FrameContext BudgetFrame = new FrameContext(0.1, 1.0, 0.2, 0.016f, 0.016f, 0, 120f, 1f, false);

        private static void TestScriptNormalEnginesUnderBudget()
        {
            ScriptProcessBudget.ResetForTests();
            var engines = new ScriptSandbox[4];
            var contexts = new RecordingPackageContext[4];
            try
            {
                for (int i = 0; i < engines.Length; i++)
                {
                    contexts[i] = new RecordingPackageContext { PackageId = "test.budget.normal." + i };
                    engines[i] = new ScriptSandbox(contexts[i].PackageId,
                        "var n = 0; function onUpdate(ctx) { n++; var t = 0; for (var j = 0; j < 2000; j++) t += j; pev.controls.set('budget.normal." + i + "', n, 0); }",
                        contexts[i], CoreServices.Instance);
                    Assert(!engines[i].IsFaulted, "normal engine " + i + " faulted at init: " + contexts[i].Recorder.ErrorsText);
                }
                for (int round = 0; round < 20; round++)
                    for (int i = 0; i < engines.Length; i++)
                        engines[i].OnFrameUpdate(BudgetFrame);
                for (int i = 0; i < engines.Length; i++)
                {
                    Assert(!engines[i].IsFaulted, "normal multi-engine workload was falsely isolated: " + contexts[i].Recorder.ErrorsText);
                    Assert(CoreServices.Instance.Controls.TryGetEffective("budget.normal." + i, out var value) && Convert.ToInt32(value) == 20,
                        "normal engine " + i + " did not execute all frames");
                    CoreServices.Instance.Controls.ClearOwner(engines[i].ScopeOwnerId);
                }
            }
            finally
            {
                for (int i = 0; i < engines.Length; i++) engines[i]?.Dispose();
                ScriptProcessBudget.ResetForTests();
            }
        }

        private static void TestScriptAggregateMemoryBudget()
        {
            ScriptProcessBudget.ResetForTests();
            long twoEngines = 2L * ScriptProcessBudget.EngineMemoryBytes;
            ScriptProcessBudget.ConfigureForTests(memoryBudgetBytes: twoEngines);
            var c1 = new RecordingPackageContext { PackageId = "test.budget.mem1" };
            var c2 = new RecordingPackageContext { PackageId = "test.budget.mem2" };
            var c3 = new RecordingPackageContext { PackageId = "test.budget.mem3" };
            var c4 = new RecordingPackageContext { PackageId = "test.budget.mem4" };
            ScriptSandbox a = null, b = null, c = null, d = null;
            try
            {
                a = new ScriptSandbox(c1.PackageId, "function onUpdate() { }", c1, CoreServices.Instance);
                b = new ScriptSandbox(c2.PackageId, "function onUpdate() { }", c2, CoreServices.Instance);
                Assert(!a.IsFaulted && !b.IsFaulted, "two engines within the aggregate memory budget must start: " + c1.Recorder.ErrorsText + c2.Recorder.ErrorsText);
                Assert(ScriptProcessBudget.LiveEngines == 2 && ScriptProcessBudget.ReservedMemoryBytes == twoEngines, "engine reservations not accounted");

                c = new ScriptSandbox(c3.PackageId, "function onUpdate() { }", c3, CoreServices.Instance);
                Assert(c.IsFaulted, "engine beyond the aggregate memory budget must be isolated at init");
                Assert(c3.Recorder.ErrorsText.Contains("aggregate memory budget"), "missing aggregate memory budget log: " + c3.Recorder.ErrorsText);
                Assert(ScriptProcessBudget.LiveEngines == 2 && ScriptProcessBudget.ReservedMemoryBytes == twoEngines, "rejected engine leaked a reservation");

                a.Dispose();
                a = null;
                Assert(ScriptProcessBudget.LiveEngines == 1 && ScriptProcessBudget.ReservedMemoryBytes == ScriptProcessBudget.EngineMemoryBytes,
                    "dispose did not release the engine's memory reservation");

                d = new ScriptSandbox(c4.PackageId, "function onUpdate(ctx) { pev.controls.set('budget.mem', 7, 0); }", c4, CoreServices.Instance);
                Assert(!d.IsFaulted, "engine must be admitted after a reservation is released: " + c4.Recorder.ErrorsText);
                d.OnFrameUpdate(BudgetFrame);
                Assert(!d.IsFaulted && CoreServices.Instance.Controls.TryGetEffective("budget.mem", out var v) && Convert.ToInt32(v) == 7,
                    "admitted engine did not run normally");
                CoreServices.Instance.Controls.ClearOwner(d.ScopeOwnerId);
            }
            finally
            {
                c?.Dispose(); b?.Dispose(); a?.Dispose(); d?.Dispose();
                if (d != null) CoreServices.Instance.Controls.ClearOwner(d.ScopeOwnerId);
                ScriptProcessBudget.ResetForTests();
            }
        }

        private static void TestScriptAggregateCpuBudget()
        {
            ScriptProcessBudget.ResetForTests();
            const string burner = "function onStart() { var t = 0; for (var i = 0; i < 15000; i++) t += i; }";
            var cA = new RecordingPackageContext { PackageId = "test.budget.cpu.a" };
            var cB = new RecordingPackageContext { PackageId = "test.budget.cpu.b" };
            var cLight = new RecordingPackageContext { PackageId = "test.budget.cpu.light" };
            ScriptSandbox a = null, b = null, light = null;
            try
            {
                // Build both engines under production limits, then shrink the process budget so the
                // regression runs in milliseconds without waiting for a real 2s/5s window.
                a = new ScriptSandbox(cA.PackageId, burner, cA, CoreServices.Instance);
                b = new ScriptSandbox(cB.PackageId, burner, cB, CoreServices.Instance);
                Assert(!a.IsFaulted && !b.IsFaulted, "burner engines must initialize: " + cA.Recorder.ErrorsText + cB.Recorder.ErrorsText);
                ScriptProcessBudget.ConfigureForTests(cpuBudgetMs: 60.0, cpuWindowMs: 1000);

                bool faulted = false;
                for (int i = 0; i < 400 && !faulted; i++)
                {
                    a.OnSessionStart(Array.Empty<PEV.Contracts.Storage.IParamSnapshot>());
                    if (a.IsFaulted) { faulted = true; break; }
                    b.OnSessionStart(Array.Empty<PEV.Contracts.Storage.IParamSnapshot>());
                    if (b.IsFaulted) { faulted = true; break; }
                }
                Assert(faulted, "sustained multi-engine CPU burn must trip the process aggregate budget");
                string offenderLog = cA.Recorder.ErrorsText + "\n" + cB.Recorder.ErrorsText;
                Assert(offenderLog.Contains("aggregate CPU budget"), "expected aggregate CPU budget isolation, got: " + offenderLog);
                Assert(!offenderLog.Contains("exceeded 150ms CPU budget"), "per-call budget tripped before the aggregate budget could be observed: " + offenderLog);

                // The isolated engine releases its reservation immediately; the remaining engine or a
                // fresh lightweight package must keep running (no cascade of innocent isolations).
                int liveAfterTrip = ScriptProcessBudget.LiveEngines;
                Assert(liveAfterTrip >= 1 && liveAfterTrip <= 2, "unexpected live engine count after isolation: " + liveAfterTrip);
                light = new ScriptSandbox(cLight.PackageId,
                    "var n = 0; function onUpdate(ctx) { n++; pev.controls.set('budget.cpu.light', n, 0); }",
                    cLight, CoreServices.Instance);
                Assert(!light.IsFaulted, "lightweight package must initialize after the offender was isolated: " + cLight.Recorder.ErrorsText);
                for (int i = 0; i < 5; i++) light.OnFrameUpdate(BudgetFrame);
                Assert(!light.IsFaulted, "lightweight package was falsely isolated: " + cLight.Recorder.ErrorsText);
                Assert(CoreServices.Instance.Controls.TryGetEffective("budget.cpu.light", out var n) && Convert.ToInt32(n) == 5,
                    "lightweight package did not execute normally");
                CoreServices.Instance.Controls.ClearOwner(light.ScopeOwnerId);
            }
            finally
            {
                a?.Dispose(); b?.Dispose(); light?.Dispose();
                if (light != null) CoreServices.Instance.Controls.ClearOwner(light.ScopeOwnerId);
                ScriptProcessBudget.ResetForTests();
            }
        }

        private static void TestScriptEditorPlaytestHandoffNoDoubleCount()
        {
            ScriptProcessBudget.ResetForTests();
            long twoEngines = 2L * ScriptProcessBudget.EngineMemoryBytes;
            ScriptProcessBudget.ConfigureForTests(memoryBudgetBytes: twoEngines);
            var sessionType = typeof(PEV.Editor.EditorPreviewHost).GetNestedType("ScriptPreviewSession", BindingFlags.NonPublic);
            Assert(sessionType != null, "ScriptPreviewSession nested type missing");
            var suspend = sessionType.GetMethod("SuspendSandbox", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            Assert(suspend != null, "SuspendSandbox method missing");
            var onInstances = sessionType.GetMethod("OnInstancesChanged", BindingFlags.Instance | BindingFlags.Public);
            var onLateUpdate = sessionType.GetMethod("OnEditorLateUpdate", BindingFlags.Instance | BindingFlags.Public);

            var c1 = new RecordingPackageContext { PackageId = "test.preview.1" };
            var c2 = new RecordingPackageContext { PackageId = "test.preview.2" };
            var p1 = new RecordingPackageContext { PackageId = "test.play.1" };
            var p2 = new RecordingPackageContext { PackageId = "test.play.2" };
            const string previewJs = "function onEditorPreview(instances, dt) { } function onUpdate(ctx) { pev.controls.set('preview.handoff', 1, 0); }";

            IDisposable s1 = null, s2 = null;
            ScriptSandbox r1 = null, r2 = null;
            try
            {
                s1 = (IDisposable)Activator.CreateInstance(sessionType,
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                    null, new object[] { "test.preview.1#preview", previewJs, c1 }, null);
                s2 = (IDisposable)Activator.CreateInstance(sessionType,
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                    null, new object[] { "test.preview.2#preview", previewJs, c2 }, null);
                Assert(ScriptProcessBudget.LiveEngines == 2 && ScriptProcessBudget.ReservedMemoryBytes == twoEngines,
                    $"expected 2 preview engines reserving {twoEngines}, got {ScriptProcessBudget.LiveEngines}/{ScriptProcessBudget.ReservedMemoryBytes}");

                // Entering editor playtest suspends preview sandboxes synchronously before live sandboxes start.
                suspend.Invoke(s1, null);
                suspend.Invoke(s2, null);
                Assert(ScriptProcessBudget.LiveEngines == 0 && ScriptProcessBudget.ReservedMemoryBytes == 0,
                    "suspending preview sessions must immediately free their script budget reservations");

                r1 = new ScriptSandbox(p1.PackageId, previewJs, p1, CoreServices.Instance);
                r2 = new ScriptSandbox(p2.PackageId, previewJs, p2, CoreServices.Instance);
                Assert(!r1.IsFaulted && !r2.IsFaulted, "playtest sandboxes must start without double-counting previews: " + p1.Recorder.ErrorsText + p2.Recorder.ErrorsText);
                Assert(ScriptProcessBudget.LiveEngines == 2 && ScriptProcessBudget.ReservedMemoryBytes == twoEngines, "playtest reservation mismatch");
                r1.OnFrameUpdate(BudgetFrame);
                r2.OnFrameUpdate(BudgetFrame);
                Assert(!r1.IsFaulted && !r2.IsFaulted, "playtest sandboxes faulted during frame");

                CoreServices.Instance.Controls.ClearOwner(r1.ScopeOwnerId);
                CoreServices.Instance.Controls.ClearOwner(r2.ScopeOwnerId);
                r1.Dispose(); r1 = null;
                r2.Dispose(); r2 = null;
                Assert(ScriptProcessBudget.LiveEngines == 0 && ScriptProcessBudget.ReservedMemoryBytes == 0, "disposed playtest sandboxes leaked slots");

                // Returning to edit mode lazily recreates the suspended preview sandboxes on demand.
                var dummy = new PEV.Contracts.Storage.IParamSnapshot[] { new DummySnapshot("test.preview.1") };
                onInstances.Invoke(s1, new object[] { dummy });
                onInstances.Invoke(s2, new object[] { dummy });
                onLateUpdate.Invoke(s1, new object[] { 0.016f });
                onLateUpdate.Invoke(s2, new object[] { 0.016f });
                Assert(ScriptProcessBudget.LiveEngines == 2 && ScriptProcessBudget.ReservedMemoryBytes == twoEngines,
                    $"expected both preview sessions to recreate after playtest, got {ScriptProcessBudget.LiveEngines}/{ScriptProcessBudget.ReservedMemoryBytes}");
                Assert(c1.Recorder.ErrorsText == "" && c2.Recorder.ErrorsText == "",
                    "preview resume logged errors: " + c1.Recorder.ErrorsText + " | " + c2.Recorder.ErrorsText);
            }
            finally
            {
                r1?.Dispose(); r2?.Dispose();
                s1?.Dispose(); s2?.Dispose();
                ScriptProcessBudget.ResetForTests();
            }
        }

        private static void TestScriptCompileHeadroomAndReservedBytes()
        {
            ScriptProcessBudget.ResetForTests();
            try
            {
                // Verify exact per-account ReservedBytes tracking instead of hardcoded EngineMemoryBytes.
                var small = ScriptProcessBudget.Acquire(1024);
                Assert(ScriptProcessBudget.ReservedMemoryBytes == 1024 && ScriptProcessBudget.LiveEngines == 1, "small reservation tracking");
                ScriptProcessBudget.Release(small);
                Assert(ScriptProcessBudget.ReservedMemoryBytes == 0 && ScriptProcessBudget.LiveEngines == 0, "small reservation release");

                // Fill the aggregate budget with 2 normal engines.
                long twoEngines = 2L * ScriptProcessBudget.EngineMemoryBytes;
                ScriptProcessBudget.ConfigureForTests(memoryBudgetBytes: twoEngines);
                var c1 = new RecordingPackageContext { PackageId = "test.hd.1" };
                var c2 = new RecordingPackageContext { PackageId = "test.hd.2" };
                var c3 = new RecordingPackageContext { PackageId = "test.hd.3" };
                var comp1 = new RecordingPackageContext { PackageId = "test.hd.compile1" };
                var comp2 = new RecordingPackageContext { PackageId = "test.hd.compile2" };
                ScriptSandbox a = null, b = null, extra = null, sComp1 = null, sComp2 = null;
                try
                {
                    a = new ScriptSandbox(c1.PackageId, "function onUpdate() {}", c1, CoreServices.Instance);
                    b = new ScriptSandbox(c2.PackageId, "function onUpdate() {}", c2, CoreServices.Instance);
                    Assert(!a.IsFaulted && !b.IsFaulted, "two live engines fit");

                    extra = new ScriptSandbox(c3.PackageId, "function onUpdate() {}", c3, CoreServices.Instance);
                    Assert(extra.IsFaulted, "3rd normal engine must still be rejected");

                    sComp1 = new ScriptSandbox(comp1.PackageId, "function onCompile(instances) {}", comp1, CoreServices.Instance, compileOnly: true);
                    Assert(!sComp1.IsFaulted, "single transient compileOnly engine must receive headroom: " + comp1.Recorder.ErrorsText);
                    Assert(ScriptProcessBudget.ReservedMemoryBytes == twoEngines + ScriptProcessBudget.EngineMemoryBytes, "compile headroom reservation");

                    sComp2 = new ScriptSandbox(comp2.PackageId, "function onCompile(instances) {}", comp2, CoreServices.Instance, compileOnly: true);
                    Assert(sComp2.IsFaulted, "2nd simultaneous compileOnly engine must be rejected");

                    sComp1.Dispose(); sComp1 = null;
                    Assert(ScriptProcessBudget.ReservedMemoryBytes == twoEngines && ScriptProcessBudget.LiveEngines == 2,
                        "disposing compileOnly engine must release its headroom");

                    // Once released, a subsequent compileOnly engine may reuse the headroom slot.
                    sComp1 = new ScriptSandbox(comp1.PackageId, "function onCompile(instances) {}", comp1, CoreServices.Instance, compileOnly: true);
                    Assert(!sComp1.IsFaulted, "headroom slot must be reusable after dispose: " + comp1.Recorder.ErrorsText);
                }
                finally
                {
                    sComp2?.Dispose(); sComp1?.Dispose(); extra?.Dispose(); b?.Dispose(); a?.Dispose();
                }
            }
            finally
            {
                ScriptProcessBudget.ResetForTests();
            }
        }

        private sealed class DummySnapshot : PEV.Contracts.Storage.IParamSnapshot
        {
            public DummySnapshot(string packageId)
            {
                PackageId = packageId;
                EventId = packageId;
                Uid = new PEV.Contracts.Storage.EventUid("00000000000000000000000000000001");
            }
            public PEV.Contracts.Storage.EventUid Uid { get; }
            public string EventId { get; }
            public string PackageId { get; }
            public string Version => "1.0.0";
            public PEV.Contracts.Storage.EventKind Kind => PEV.Contracts.Storage.EventKind.Action;
            public int? Floor => 0;
            public bool Enabled => true;
            public string Tag => "";
            public IReadOnlyDictionary<string, object> Raw { get; } = new Dictionary<string, object>();
            public bool Has(string name) => false;
            public T Get<T>(string name, T fallback = default) => fallback;
            public string GetString(string name, string fallback = "") => fallback;
            public double GetDouble(string name, double fallback = 0.0) => fallback;
            public float GetFloat(string name, float fallback = 0f) => fallback;
            public int GetInt(string name, int fallback = 0) => fallback;
            public bool GetBool(string name, bool fallback = false) => fallback;
        }
    }
}
