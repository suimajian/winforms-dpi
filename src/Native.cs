using System;
using System.Runtime.InteropServices;

namespace WinformsDpi
{
    /// <summary>Win32 entry points the samples need, kept in one place.</summary>
    internal static class Native
    {
        [DllImport("user32.dll")]
        internal static extern uint GetDpiForSystem();

        [DllImport("user32.dll")]
        internal static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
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
        private static bool _dpiResolved;

        private static void ResolveDpi()
        {
            if (_dpiResolved)
                return;
            _dpiResolved = true;
            if (User32 == IntPtr.Zero)
                return;
            IntPtr window = GetProcAddress(User32, "GetDpiForWindow");
            IntPtr system = GetProcAddress(User32, "GetDpiForSystem");
            if (window != IntPtr.Zero)
                _getDpiForWindow = (GetDpiForWindowSignature)Marshal.GetDelegateForFunctionPointer(
                    window, typeof(GetDpiForWindowSignature));
            if (system != IntPtr.Zero)
                _getDpiForSystem = (GetDpiForSystemSignature)Marshal.GetDelegateForFunctionPointer(
                    system, typeof(GetDpiForSystemSignature));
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

        // ---- job objects -------------------------------------------------

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        internal static extern IntPtr CreateJobObject(IntPtr attributes, string name);

        [DllImport("kernel32.dll")]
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
