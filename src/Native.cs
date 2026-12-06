using System;
using System.Runtime.InteropServices;

namespace WinformsDpi
{
    /// <summary>Win32 entry points the samples need, kept in one place.</summary>
    internal static class Native
    {
        // No direct DllImport for GetDpiForSystem/GetDpiForWindow on purpose: they
        // only exist on Windows 10 1607+, and a typed DllImport throws
        // EntryPointNotFoundException at the call site on Windows 7/8.1. Everything
        // below goes through the runtime resolver instead.

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool SetProcessDPIAware();

        // ---- DPI, resolved at runtime -------------------------------------
        // GetDpiForSystem/GetDpiForWindow only exist on Windows 10 1607+. A direct
        // DllImport throws EntryPointNotFoundException on Windows 7/8.1 — at call
        // time, on the user's machine, not while compiling. Look them up once.

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string fileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string procName);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint GetDpiForWindowSignature(IntPtr hwnd);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate uint GetDpiForSystemSignature();

        private static readonly IntPtr User32 = LoadLibrary("user32.dll");
        private static GetDpiForWindowSignature _getDpiForWindow;
        private static GetDpiForSystemSignature _getDpiForSystem;
        private static volatile bool _dpiResolved;
        private static readonly object _dpiLock = new object();

        private static void ResolveDpi()
        {
            // Double-checked locking, and the write to _dpiResolved happens *last*.
            //
            // The original version set _dpiResolved = true first and then filled in
            // the delegates. A second thread that entered during that window saw the
            // flag, returned immediately, and found _getDpiForSystem still null — so
            // SystemDpi() answered 0 ("DPI unknown"), DpiFactor fell back to 1.0 and
            // the form silently did not scale. Measured with 64 threads racing the
            // first call: 610 of 25600 calls returned 0.
            //
            // The flag is volatile so the unlocked fast-path read is ordered against
            // the delegate writes above it. Without that, the ECMA CLI memory model
            // permits a thread to see _dpiResolved == true while the delegates are
            // still null — the same bug, reintroduced. x86/x64 store buffers happen
            // to be FIFO so it does not reproduce there; ARM64 Windows is the case
            // that matters. The lock is still needed: two threads must not both build
            // delegates, and the publication has to be atomic for all three fields.
            if (_dpiResolved)
                return;
            lock (_dpiLock)
            {
                if (_dpiResolved)
                    return;
                if (User32 == IntPtr.Zero)
                {
                    // Nothing to resolve; still mark it so the failed LoadLibrary is
                    // not retried on every call.
                    _dpiResolved = true;
                    return;
                }
                IntPtr window = GetProcAddress(User32, "GetDpiForWindow");
                IntPtr system = GetProcAddress(User32, "GetDpiForSystem");
                if (window != IntPtr.Zero)
                    _getDpiForWindow = (GetDpiForWindowSignature)Marshal.GetDelegateForFunctionPointer(
                        window, typeof(GetDpiForWindowSignature));
                if (system != IntPtr.Zero)
                    _getDpiForSystem = (GetDpiForSystemSignature)Marshal.GetDelegateForFunctionPointer(
                        system, typeof(GetDpiForSystemSignature));
                _dpiResolved = true;
            }
        }

        /// <summary>True when this Windows build exposes the per-window DPI API.</summary>
        internal static bool DpiApiAvailable
        {
            get { ResolveDpi(); return _getDpiForSystem != null; }
        }

        /// <summary>System DPI, or 0 when the API is missing (caller falls back to 96).</summary>
        internal static uint SystemDpi()
        {
            ResolveDpi();
            return _getDpiForSystem == null ? 0u : _getDpiForSystem();
        }

        /// <summary>Window DPI, or 0 when unknown/unsupported.</summary>
        internal static uint WindowDpi(IntPtr hwnd)
        {
            ResolveDpi();
            if (hwnd == IntPtr.Zero || _getDpiForWindow == null)
                return 0u;
            return _getDpiForWindow(hwnd);
        }

        // ---- DPI awareness, also runtime-resolved --------------------------

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate bool SetProcessDpiAwarenessContextSignature(IntPtr context);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int SetProcessDpiAwarenessSignature(int value);

        private static IntPtr _shcore;
        private static SetProcessDpiAwarenessContextSignature _setAwarenessContext;
        private static SetProcessDpiAwarenessSignature _setAwareness;
        private static volatile bool _awarenessResolved;
        private static readonly object _awarenessLock = new object();

        private static void ResolveAwareness()
        {
            // Same publish order as ResolveDpi: fill the delegates, then set the flag.
            // A thread that saw the flag before the delegates were assigned called
            // SetProcessDpiAwarenessContext() with a null delegate and got "false",
            // which the ladder in DpiAwareness read as "this Windows has no such
            // API" — so a per-monitor request was silently downgraded to system.
            if (_awarenessResolved)
                return;
            lock (_awarenessLock)
            {
                if (_awarenessResolved)
                    return;
                if (User32 != IntPtr.Zero)
                {
                    IntPtr proc = GetProcAddress(User32, "SetProcessDpiAwarenessContext");
                    if (proc != IntPtr.Zero)
                        _setAwarenessContext = (SetProcessDpiAwarenessContextSignature)
                            Marshal.GetDelegateForFunctionPointer(proc, typeof(SetProcessDpiAwarenessContextSignature));
                }
                // LoadLibrary bumps the module's reference count; re-resolving (the
                // race test does it 200 times) would leak one reference per call.
                if (_shcore == IntPtr.Zero)
                    _shcore = LoadLibrary("shcore.dll");
                if (_shcore != IntPtr.Zero)
                {
                    IntPtr proc = GetProcAddress(_shcore, "SetProcessDpiAwareness");
                    if (proc != IntPtr.Zero)
                        _setAwareness = (SetProcessDpiAwarenessSignature)
                            Marshal.GetDelegateForFunctionPointer(proc, typeof(SetProcessDpiAwarenessSignature));
                }
                _awarenessResolved = true;
            }
        }

        /// <summary>Win10 1703+. Returns false when the API is missing or the value is rejected.</summary>
        internal static bool SetProcessDpiAwarenessContext(int value)
        {
            ResolveAwareness();
            if (_setAwarenessContext == null)
                return false;
            return _setAwarenessContext(new IntPtr(value));
        }

        /// <summary>Win8.1+ (shcore). Returns true on S_OK.</summary>
        internal static bool SetProcessDpiAwareness(int value)
        {
            ResolveAwareness();
            if (_setAwareness == null)
                return false;
            return _setAwareness(value) == 0;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr GetThreadDpiAwarenessContextSignature();

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int GetAwarenessFromDpiAwarenessContextSignature(IntPtr context);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate bool AreDpiAwarenessContextsEqualSignature(IntPtr a, IntPtr b);

        private static GetThreadDpiAwarenessContextSignature _getThreadContext;
        private static GetAwarenessFromDpiAwarenessContextSignature _getAwareness;
        private static AreDpiAwarenessContextsEqualSignature _contextsEqual;
        private static volatile bool _queryResolved;
        private static readonly object _queryLock = new object();

        private static void ResolveQuery()
        {
            if (_queryResolved)
                return;
            lock (_queryLock)
            {
                if (_queryResolved)
                    return;
                if (User32 == IntPtr.Zero)
                {
                    _queryResolved = true;
                    return;
                }
                IntPtr thread = GetProcAddress(User32, "GetThreadDpiAwarenessContext");
                IntPtr from = GetProcAddress(User32, "GetAwarenessFromDpiAwarenessContext");
                IntPtr equal = GetProcAddress(User32, "AreDpiAwarenessContextsEqual");
                if (thread != IntPtr.Zero)
                    _getThreadContext = (GetThreadDpiAwarenessContextSignature)
                        Marshal.GetDelegateForFunctionPointer(thread, typeof(GetThreadDpiAwarenessContextSignature));
                if (from != IntPtr.Zero)
                    _getAwareness = (GetAwarenessFromDpiAwarenessContextSignature)
                        Marshal.GetDelegateForFunctionPointer(from, typeof(GetAwarenessFromDpiAwarenessContextSignature));
                if (equal != IntPtr.Zero)
                    _contextsEqual = (AreDpiAwarenessContextsEqualSignature)
                        Marshal.GetDelegateForFunctionPointer(equal, typeof(AreDpiAwarenessContextsEqualSignature));
                _queryResolved = true;
            }
        }

        /// <summary>
        /// What this process's DPI awareness actually is, as a word matching the
        /// values <see cref="DpiAwareness.Level"/> uses.
        ///
        /// Needed because the setters cannot be used as getters: once awareness is
        /// set — by a manifest, by the host process, or by an earlier call — every
        /// setter fails, and a caller that only checks the return value concludes
        /// "DPI awareness is broken" when it is already exactly what it wanted.
        /// Returns "unknown" when the API predates Windows 10 1607.
        /// </summary>
        internal static string CurrentAwareness()
        {
            ResolveQuery();
            if (_getThreadContext == null || _getAwareness == null)
                return "unknown";
            IntPtr context = _getThreadContext();
            switch (_getAwareness(context))
            {
                case 0: return "unaware";
                case 1: return "system";
                case 2:
                    // The enum does not separate v1 from v2; the context value does.
                    if (_contextsEqual != null && _contextsEqual(context, new IntPtr(-4)))
                        return "per-monitor-v2";
                    return "per-monitor";
                default: return "unknown";
            }
        }

        /// <summary>
        /// True when the process is per-monitor aware (v1 or v2), by asking Windows.
        ///
        /// Unlike <see cref="CurrentAwareness"/> this needs no string comparison and
        /// is safe to call before any setter.
        /// </summary>
        internal static bool IsPerMonitor()
        {
            ResolveQuery();
            if (_getThreadContext == null || _getAwareness == null)
                return false;
            return _getAwareness(_getThreadContext()) == 2;
        }

        // ---- job objects -------------------------------------------------

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern IntPtr CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool SetInformationJobObject(IntPtr job, int infoClass,
            IntPtr info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool CloseHandle(IntPtr handle);

        internal const int JobObjectExtendedLimitInformation = 9;
        internal const uint JobObjectLimitKillOnJobClose = 0x2000;

        [StructLayout(LayoutKind.Sequential)]
        internal struct JobObjectBasicLimitInformation
        {
            internal long PerProcessUserTimeLimit;
            internal long PerJobUserTimeLimit;
            internal uint LimitFlags;
            internal UIntPtr MinimumWorkingSetSize;
            internal UIntPtr MaximumWorkingSetSize;
            internal uint ActiveProcessLimit;
            internal UIntPtr Affinity;
            internal uint PriorityClass;
            internal uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct IoCounters
        {
            internal ulong ReadOperationCount;
            internal ulong WriteOperationCount;
            internal ulong OtherOperationCount;
            internal ulong ReadTransferCount;
            internal ulong WriteTransferCount;
            internal ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct JobObjectExtendedLimitInformationStruct
        {
            internal JobObjectBasicLimitInformation BasicLimitInformation;
            internal IoCounters IoInfo;
            internal UIntPtr ProcessMemoryLimit;
            internal UIntPtr JobMemoryLimit;
            internal UIntPtr PeakProcessMemoryUsed;
            internal UIntPtr PeakJobMemoryUsed;
        }
    }
}
