using System;

namespace WinformsDpi
{
    /// <summary>
    /// Turns the process into a per-monitor-DPI-aware one, best effort, without a
    /// manifest.
    ///
    /// Call this once, first thing in <c>Main</c>, before any window exists. The
    /// ladder is: <c>SetProcessDpiAwarenessContext(PER_MONITOR_AWARE_V2)</c> on
    /// Windows 10 1703+, then the 1607-era <c>SetProcessDpiAwareness</c> from
    /// shcore, then the Vista-era <c>SetProcessDPIAware</c>. Each step is resolved
    /// at runtime, so an old Windows build costs nothing.
    ///
    /// A manifest is still the better answer when the app already has one: it
    /// applies before the first window is created, while this call runs after the
    /// runtime has started. This exists for apps that have no manifest and do not
    /// want to add a build step.
    /// </summary>
    public static class DpiAwareness
    {
        private const int PerMonitorAwareV2 = -4;
        private const int PerMonitorAware = 2;
        private const int SystemAware = 1;

        // A backing field rather than an auto-property: `volatile` cannot be applied
        // to a property, and without it a reader on another thread can keep seeing
        // "not requested" long after the ladder published the real level.
        private static volatile string _level = "not requested";

        /// <summary>What <see cref="EnablePerMonitor"/> managed to obtain.</summary>
        public static string Level
        {
            get { return _level; }
            private set { _level = value; }
        }

        /// <summary>Returns true when a per-monitor level was accepted.</summary>
        /// <remarks>
        /// The ladder is serialized: two concurrent calls would otherwise each run the
        /// setters and the loser could publish its Level last, describing an awareness
        /// the process does not have. Level is volatile so a reader on another thread
        /// sees the published value rather than the initializer.
        /// </remarks>
        public static bool EnablePerMonitor()
        {
            lock (Ladder)
            {
                return EnablePerMonitorLocked();
            }
        }

        private static readonly object Ladder = new object();

        private static bool EnablePerMonitorLocked()
        {
            if (Native.SetProcessDpiAwarenessContext(PerMonitorAwareV2))
            {
                Level = "per-monitor-v2";
                return true;
            }
            if (Native.SetProcessDpiAwareness(PerMonitorAware))
            {
                Level = "per-monitor";
                return true;
            }
            // SetProcessDPIAware() is not a reliable signal: it returns TRUE even when
            // the process is already per-monitor aware and nothing changed (observed
            // on Windows 11: TRUE with GetLastError()==ERROR_ACCESS_DENIED). Trusting
            // it here would report "system" for a process that is in fact already
            // per-monitor, which is the one thing a caller must not be told.
            if (Native.SetProcessDPIAware() && !Native.IsPerMonitor())
            {
                Level = "system";
                return false;
            }
            // Every setter was refused, so the awareness was decided before this call:
            // a manifest, the host process, or an earlier call. Report what the process
            // actually is instead of "unchanged" — that value is what the caller needs
            // to decide whether WM_DPICHANGED will arrive.
            Level = Native.CurrentAwareness();
            return IsPerMonitor(Level);
        }

        /// <summary>System-aware only: one DPI for the whole session, no WM_DPICHANGED.</summary>
        public static bool EnableSystemAware()
        {
            lock (Ladder)
            {
                return EnableSystemAwareLocked();
            }
        }

        private static bool EnableSystemAwareLocked()
        {
            if (Native.SetProcessDpiAwareness(SystemAware))
            {
                Level = "system";
                return true;
            }
            if (Native.SetProcessDPIAware() && !Native.IsPerMonitor())
            {
                Level = "system (legacy api)";
                return true;
            }
            Level = Native.CurrentAwareness();
            return Level.StartsWith("system", StringComparison.Ordinal);
        }

        private static bool IsPerMonitor(string level)
        {
            return level.StartsWith("per-monitor", StringComparison.Ordinal);
        }
    }
}
