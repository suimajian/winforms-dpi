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

        /// <summary>What <see cref="EnablePerMonitor"/> managed to obtain.</summary>
        public static string Level { get; private set; }

        static DpiAwareness()
        {
            Level = "not requested";
        }

        /// <summary>Returns true when a per-monitor level was accepted.</summary>
        public static bool EnablePerMonitor()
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
            if (Native.SetProcessDPIAware())
            {
                Level = "system";
                return false;
            }
            Level = "unchanged (already set, or unsupported)";
            return false;
        }

        /// <summary>System-aware only: one DPI for the whole session, no WM_DPICHANGED.</summary>
        public static bool EnableSystemAware()
        {
            if (Native.SetProcessDpiAwareness(SystemAware))
            {
                Level = "system";
                return true;
            }
            if (Native.SetProcessDPIAware())
            {
                Level = "system (legacy api)";
                return true;
            }
            Level = "unchanged (already set, or unsupported)";
            return false;
        }
    }
}
