using System;
using PEV.Core;

namespace PEV.Host.ADOFAI
{
    /// <summary>
    /// Public entry point that binds the game-facing service implementations to PEV.Core's
    /// internal host-runtime gateway. Calling it never applies Harmony patches: Plugin.Load
    /// patches both assemblies itself, and headless tests use the service-only path.
    /// </summary>
    public static class HostBootstrap
    {
        private static readonly object Sync = new object();
        private static IHostRuntime _installed;

        /// <summary>
        /// Installs the seven host services without any Harmony patch pass. Safe to call more
        /// than once; a failed install clears the gateway instead of leaving a half-host.
        /// </summary>
        public static bool InstallServices(Action<string> log = null) => Install(null, log);

        /// <summary>
        /// Installs the seven host services for a PEV.Core install directory. <paramref name="hostDirectory"/>
        /// is informational (Core already loaded this assembly from it). Idempotent for the
        /// same Host load and rollback-safe on failure.
        /// </summary>
        public static bool Install(string hostDirectory, Action<string> log = null)
        {
            lock (Sync)
            {
                try
                {
                    if (_installed != null && ReferenceEquals(HostRuntimeGateway.Current, _installed))
                    {
                        Log(log, "PEV.Host.ADOFAI services already installed");
                        return true;
                    }
                    // A previous Host load or failed Core patch pass may have left a stale slot.
                    HostRuntimeGateway.Clear();
                    var runtime = new AdofaiHostRuntime();
                    HostRuntimeGateway.Install(runtime, typeof(HostBootstrap).Assembly);
                    _installed = runtime;
                    Log(log, "PEV.Host.ADOFAI services installed" +
                        (string.IsNullOrEmpty(hostDirectory) ? "" : " from " + hostDirectory));
                    return true;
                }
                catch (Exception e)
                {
                    try { HostRuntimeGateway.Clear(); } catch { }
                    _installed = null;
                    Log(log, "PEV.Host.ADOFAI service install failed: " + e);
                    return false;
                }
            }
        }

        private static void Log(Action<string> log, string message)
        {
            try { log?.Invoke(message); } catch { }
        }
    }
}
