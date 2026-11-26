using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinformsDpi
{
    /// <summary>
    /// A job object that kills everything inside it when the handle closes.
    ///
    /// A desktop shell that starts a worker process needs the worker to die with it.
    /// <c>Process.Kill()</c> in a finally block handles the polite case and fails in
    /// every other one: the user kills the shell from Task Manager, the shell
    /// crashes, the machine is shut down hard. The worker keeps running, holds the
    /// port, and the next launch finds its port taken or its data directory locked.
    ///
    /// A job object with <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c> moves that
    /// guarantee into the kernel: when the last handle to the job closes — including
    /// because the creating process died — Windows terminates every process assigned
    /// to it.
    ///
    /// Keep the instance alive for the lifetime of the shell; disposing it kills the
    /// children on purpose.
    /// </summary>
    public sealed class KillOnCloseJob : IDisposable
    {
        private IntPtr _handle;

        public KillOnCloseJob()
        {
            _handle = Native.CreateJobObject(IntPtr.Zero, null);
            if (_handle == IntPtr.Zero)
                throw new InvalidOperationException("CreateJobObject failed: " + Marshal.GetLastWin32Error());

            var info = new Native.JobObjectExtendedLimitInformationStruct();
            info.BasicLimitInformation.LimitFlags = Native.JobObjectLimitKillOnJobClose;

            int size = Marshal.SizeOf(typeof(Native.JobObjectExtendedLimitInformationStruct));
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(info, buffer, false);
                if (!Native.SetInformationJobObject(_handle, Native.JobObjectExtendedLimitInformation, buffer, (uint)size))
                    throw new InvalidOperationException("SetInformationJobObject failed: " + Marshal.GetLastWin32Error());
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        public bool IsValid
        {
            get { return _handle != IntPtr.Zero; }
        }

        /// <summary>
        /// Put a freshly started child into the job. Assign before the child has a
        /// chance to spawn its own children, or those grandchildren stay outside.
        /// </summary>
        public bool Assign(Process process)
        {
            if (process == null) throw new ArgumentNullException("process");
            if (_handle == IntPtr.Zero) return false;
            return Native.AssignProcessToJobObject(_handle, process.Handle);
        }

        public void Dispose()
        {
            if (_handle == IntPtr.Zero) return;
            Native.CloseHandle(_handle);
            _handle = IntPtr.Zero;
        }
    }
}
