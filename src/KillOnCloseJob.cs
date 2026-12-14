using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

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
    /// children on purpose. The handle lives in a <see cref="SafeHandle"/>, so even
    /// if the instance is simply dropped, the finalizer closes the handle and the
    /// children are terminated instead of outliving a leaked handle.
    /// </summary>
    public sealed class KillOnCloseJob : IDisposable
    {
        private const int ErrorInvalidHandle = 6;

        private readonly JobHandle _handle;

        public KillOnCloseJob()
        {
            IntPtr raw = Native.CreateJobObject(IntPtr.Zero, null);
            if (raw == IntPtr.Zero)
                throw new InvalidOperationException("CreateJobObject failed: " + Marshal.GetLastWin32Error());

            var info = new Native.JobObjectExtendedLimitInformationStruct();
            info.BasicLimitInformation.LimitFlags = Native.JobObjectLimitKillOnJobClose;

            int size = Marshal.SizeOf(typeof(Native.JobObjectExtendedLimitInformationStruct));
            IntPtr buffer = IntPtr.Zero;
            try
            {
                // AllocHGlobal is inside the try: if it throws, the catch below
                // still closes the job handle instead of orphaning it.
                buffer = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(info, buffer, false);
                if (!Native.SetInformationJobObject(raw, Native.JobObjectExtendedLimitInformation, buffer, (uint)size))
                    throw new InvalidOperationException(
                        "SetInformationJobObject failed: " + Marshal.GetLastWin32Error());

                _handle = new JobHandle(raw);
                raw = IntPtr.Zero; // ownership moved to the SafeHandle
            }
            catch (Exception)
            {
                // Close before rethrowing: the job object has no owner now, and a
                // leaked handle keeps KILL_ON_JOB_CLOSE from ever firing.
                if (raw != IntPtr.Zero && !Native.CloseHandle(raw))
                    Debug.WriteLine("KillOnCloseJob: CloseHandle failed in constructor cleanup: "
                        + Marshal.GetLastWin32Error());
                throw;
            }
            finally
            {
                if (buffer != IntPtr.Zero)
                    Marshal.FreeHGlobal(buffer);
            }
        }

        public bool IsValid
        {
            get { return _handle != null && !_handle.IsClosed && !_handle.IsInvalid; }
        }

        /// <summary>
        /// Win32 error from the most recent failed <see cref="Assign(Process)"/>,
        /// or 0 when the last call succeeded. Lets the caller tell a nested-job
        /// refusal apart from a child that already exited.
        /// </summary>
        public int LastError { get; private set; }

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
        /// A child that has already exited, or whose <see cref="Process"/> object
        /// was disposed, also returns false rather than throwing. Use
        /// <see cref="Assign(Process, out int)"/> or <see cref="LastError"/> for
        /// the reason.
        /// </summary>
        public bool Assign(Process process)
        {
            int error;
            return Assign(process, out error);
        }

        /// <summary>As <see cref="Assign(Process)"/>, with the Win32 error.</summary>
        public bool Assign(Process process, out int win32Error)
        {
            if (process == null) throw new ArgumentNullException("process");
            win32Error = 0;

            JobHandle handle = _handle;
            if (handle == null || handle.IsClosed || handle.IsInvalid)
            {
                win32Error = ErrorInvalidHandle;
                LastError = win32Error;
                return false;
            }

            // DangerousAddRef pins the handle for the duration of the call, so a
            // concurrent Dispose cannot close it (and let Windows recycle the
            // value for an unrelated object) while AssignProcessToJobObject is
            // still using it. If Dispose won the race, AddRef throws instead.
            bool added = false;
            try
            {
                handle.DangerousAddRef(ref added);

                IntPtr processHandle;
                try
                {
                    processHandle = process.Handle;
                }
                catch (ObjectDisposedException)
                {
                    // ObjectDisposedException derives from InvalidOperationException,
                    // so it has to be caught first or the clause below swallows it
                    // (and csc rejects the unreachable one as CS0160).
                    win32Error = ErrorInvalidHandle;
                    return false;
                }
                catch (InvalidOperationException)
                {
                    // No handle was ever opened, or the child already exited.
                    win32Error = ErrorInvalidHandle;
                    return false;
                }
                catch (Win32Exception ex)
                {
                    win32Error = ex.NativeErrorCode;
                    return false;
                }

                if (!Native.AssignProcessToJobObject(handle.DangerousGetHandle(), processHandle))
                {
                    win32Error = Marshal.GetLastWin32Error();
                    return false;
                }
                return true;
            }
            catch (ObjectDisposedException)
            {
                win32Error = ErrorInvalidHandle;
                return false;
            }
            finally
            {
                if (added)
                    handle.DangerousRelease();
                LastError = win32Error;
            }
        }

        public void Dispose()
        {
            // Closing the last handle is what terminates the children, so this is
            // deliberately not a "quiet" dispose. SafeHandle.Dispose is idempotent
            // and thread-safe, so a second call cannot close a recycled value.
            if (_handle != null)
                _handle.Dispose();
        }

        private sealed class JobHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            internal JobHandle(IntPtr handle) : base(true)
            {
                SetHandle(handle);
            }

            protected override bool ReleaseHandle()
            {
                bool closed = Native.CloseHandle(handle);
                if (!closed)
                    Debug.WriteLine("KillOnCloseJob: CloseHandle failed: "
                        + Marshal.GetLastWin32Error());
                return closed;
            }
        }
    }
}
