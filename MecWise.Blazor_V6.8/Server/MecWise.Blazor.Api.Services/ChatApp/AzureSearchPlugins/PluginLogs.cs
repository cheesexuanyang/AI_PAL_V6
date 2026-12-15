using System;
using System.IO;
using System.Text;

namespace MecWise.Blazor.Api.Services.AzureSearchPlugins
{
    /// <summary>
    /// Lightweight file logger for chatbot retrieval diagnostics — query expansion,
    /// question classification, and hybrid/semantic search. Writes timestamped lines
    /// to a daily .txt file so these features can be verified in environments where
    /// the console is not visible (IIS, Windows service, etc.).
    ///
    /// Default location: C:\Logs\DataSourcePlugin_{yyyyMMdd}.txt
    /// Override the folder with the MECWISE_PLUGIN_LOG_DIR environment variable.
    ///
    /// CURRENTLY HARD-OFF FOR RELEASE: the DisabledForRelease field below is true, so this
    /// class writes nothing at all and creates no file or folder, whatever the switches
    /// described next are set to. Set it to false to re-enable them.
    ///
    /// MASTER SWITCH: writing to that folder is OFF by default. Nothing here touches
    /// disk unless MECWISE_PLUGIN_LOG=1 is set (then restart the app pool). This gate
    /// sits below every per-feature switch (MECWISE_ACTION_LOG, MECWISE_RAG_LOGS,
    /// MECWISE_SQL_LOG, MECWISE_PERF_LOG), so no combination of those produces a file
    /// while it is off — turning one on for debugging now also needs this one on.
    ///
    /// Logging never throws: any failure to write is swallowed so a logging problem
    /// can never break a chatbot request.
    /// </summary>
    internal static class PluginLogs
    {
        private static readonly object _lock = new object();
        private static readonly string _logDir;

        /// <summary>
        /// RELEASE HARD-OFF. While this is true, this class never touches disk — no log file is
        /// created and no folder is made — no matter what MECWISE_PLUGIN_LOG, MECWISE_ACTION_LOG,
        /// MECWISE_RAG_LOGS, MECWISE_SQL_LOG or MECWISE_PERF_LOG are set to, and no matter whether
        /// a LOGGING_ON.txt flag file is present. It overrides every switch below.
        ///
        /// Set to false to hand control back to those switches (which are themselves off by
        /// default, so that alone still produces no file until one is turned on).
        ///
        /// MUST stay declared above Enabled/FlagFileOn/PerfEnabled: static field initializers run
        /// in textual order, so moving it below them would leave it false while they are computed
        /// and silently switch logging back on.
        /// </summary>
        // 2026-09-01: set back to true for the release hand-off. Flip to false only for a local
        // test round, and flip it back before sending files out.
        // 2026-09-21: FALSE for the YOLO inspection test round. MUST GO BACK TO TRUE before
        // these files are sent out.
        // 2026-09-28: back to true.
        private static readonly bool DisabledForRelease = true;

        /// <summary>
        /// Master gate for all disk (and console) output from this logger. Off unless
        /// MECWISE_PLUGIN_LOG is 1/true — and forced off by <see cref="DisabledForRelease"/>.
        /// </summary>
        internal static readonly bool Enabled =
            !DisabledForRelease &&
            (Environment.GetEnvironmentVariable("MECWISE_PLUGIN_LOG") == "1" ||
             string.Equals(Environment.GetEnvironmentVariable("MECWISE_PLUGIN_LOG"), "true", StringComparison.OrdinalIgnoreCase) ||
             FlagFileExists());

        /// <summary>
        /// Second way to switch logging on: drop an empty file named LOGGING_ON.txt in the log
        /// folder (C:\Logs by default). Equivalent to MECWISE_PLUGIN_LOG=1 — delete it to switch
        /// logging back off.
        ///
        /// It exists because machine-level environment variables are read by the Service Control
        /// Manager at boot: IIS worker processes inherit their environment from WAS, which
        /// inherited it from services.exe at startup, so a newly-set variable stays invisible to
        /// IIS through an app-pool recycle AND an iisreset — it needs a reboot. A file needs
        /// neither admin rights nor a reboot, only an app-pool recycle (this is read once at
        /// startup, like the variables).
        /// </summary>
        internal const string FlagFileName = "LOGGING_ON.txt";

        /// <summary>
        /// True when the flag file is present. The per-feature switches (MECWISE_ACTION_LOG etc.)
        /// honour this too, so the one file turns on both the master gate and the diagnostics —
        /// otherwise it would produce an empty log.
        /// </summary>
        internal static readonly bool FlagFileOn = !DisabledForRelease && FlagFileExists();

        private static bool FlagFileExists()
        {
            try { return File.Exists(Path.Combine(ResolveLogDir(), FlagFileName)); }
            catch { return false; }   // logging must never break a request, not even while deciding whether to log
        }

        private static string ResolveLogDir()
        {
            string dir = Environment.GetEnvironmentVariable("MECWISE_PLUGIN_LOG_DIR");
            return string.IsNullOrWhiteSpace(dir) ? @"C:\Logs" : dir;
        }

        static PluginLogs()
        {
            _logDir = ResolveLogDir();
        }

        /// <summary>Full path of the file the current day's logs are written to.</summary>
        public static string CurrentLogPath =>
            Path.Combine(_logDir, $"DataSourcePlugin_{DateTime.Now:yyyyMMdd}.txt");

        // [AgentPerf] stopwatch-and-receipt lines: one per agent turn, durations and token counts
        // ONLY — never message or document content — so unlike the diagnostic switches this one is
        // safe to leave on in production permanently (subject to the Enabled master switch above,
        // which is off by default). Enabled by MECWISE_PERF_LOG=1, and also
        // whenever MECWISE_ACTION_LOG diagnostics are on (a test round should get both without a
        // second env var + iisreset).
        internal static readonly bool PerfEnabled =
            !DisabledForRelease &&
            (Environment.GetEnvironmentVariable("MECWISE_PERF_LOG") == "1" ||
             string.Equals(Environment.GetEnvironmentVariable("MECWISE_PERF_LOG"), "true", StringComparison.OrdinalIgnoreCase) ||
             Environment.GetEnvironmentVariable("MECWISE_ACTION_LOG") == "1" ||
             string.Equals(Environment.GetEnvironmentVariable("MECWISE_ACTION_LOG"), "true", StringComparison.OrdinalIgnoreCase));

        internal static void Perf(string message)
        {
            if (PerfEnabled) Write(message);
        }

        public static void Write(string message)
        {
            // Master switch: no file, no console, no work at all when logging is off.
            if (!Enabled) return;

            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";

            // Still echo to console where it happens to be visible; never relied upon.
            try { Console.WriteLine(line); } catch { /* ignore */ }

            try
            {
                lock (_lock)
                {
                    Directory.CreateDirectory(_logDir);
                    File.AppendAllText(CurrentLogPath, line + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { /* swallow — logging must never break the request */ }
        }
    }
}
