using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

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
                {
                    // Close before throwing: the job object has no owner now, and a
                    // leaked handle keeps KILL_ON_JOB_CLOSE from ever firing.
                    int err = Marshal.GetLastWin32Error();
                    Native.CloseHandle(_handle);
                    _handle = IntPtr.Zero;
                    throw new InvalidOperationException("SetInformationJobObject failed: " + err);
                }
            }
            catch (Exception)
            {
                // The AllocHGlobal pair below must still run, and any other failure
                // here (StructureToPtr) leaves the same orphaned handle behind.
                if (_handle != IntPtr.Zero)
                {
                    Native.CloseHandle(_handle);
                    _handle = IntPtr.Zero;
                }
                throw;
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
        ///
        /// This is best-effort, not a guarantee: <see cref="Process.Start()"/> only
        /// returns once the child is already running, so a child that spawns a helper
        /// in its first milliseconds can beat this call. To make it airtight, create
        /// the child suspended (CreateProcess + CREATE_SUSPENDED), assign, then
        /// ResumeThread — or use PROC_THREAD_ATTRIBUTE_JOB_LIST on Win10 1607+.
        ///
        /// Returns false and leaves the child running when assignment fails. The
        /// usual cause is that this process is itself inside a job that does not
        /// allow nested jobs (Windows 7, or any host that created its job without
        /// JOB_OBJECT_LIMIT_BREAKAWAY_OK); there is nothing to fix here, and the
        /// caller decides whether a child that may outlive the shell is acceptable.
        /// </summary>
        public bool Assign(Process process)
        {
            if (process == null) throw new ArgumentNullException("process");
            if (_handle == IntPtr.Zero) return false;
            return Native.AssignProcessToJobObject(_handle, process.Handle);
        }

        public void Dispose()
        {
            // Closing the last handle is what terminates the children, so this is
            // deliberately not a "quiet" dispose. Guard against a second call: a
            // CloseHandle on a recycled value would close somebody else's handle.
            // Exchange, not read-then-write: two threads can both read the same
            // non-zero value and both close it.
            IntPtr handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
            if (handle == IntPtr.Zero) return;
            Native.CloseHandle(handle);
        }
    }
}
