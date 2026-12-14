using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using WinformsDpi;

namespace WinformsDpi.Tests
{
    /// <summary>
    /// Regression test for the lazy initialisation in <see cref="Native"/>.
    ///
    /// The entry points are resolved once, on first use, because GetDpiForWindow
    /// does not exist before Windows 10 1607 and a direct DllImport would throw at
    /// call time. The original resolver set its "done" flag *before* assigning the
    /// delegates, so a second thread that arrived during that window returned at
    /// once with both delegates still null. SystemDpi() then answered 0 — "DPI
    /// unknown" — and DpiScaledForm.DpiFactor fell back to 1.0, so the form did not
    /// scale at all. Nothing threw, nothing was logged.
    ///
    /// Measured before the fix with 64 threads racing the first call: 610 of 25600
    /// calls returned 0. The test is written to fail loudly on that, but it can
    /// only observe the bug when the race actually lands, so the thread count and
    /// the round count are both generous and a single zero is a failure.
    ///
    /// Exit code 0 = pass, 1 = fail. Run by build.ps1 -Test and by CI.
    /// </summary>
    internal static class DpiRaceTest
    {
        private const int Threads = 64;
        private const int Rounds = 200;

        private static readonly BindingFlags Private =
            BindingFlags.NonPublic | BindingFlags.Static;

        /// <summary>Put the resolver back in its "never called" state.</summary>
        private static void Reset(Type type, string flag, params string[] delegates)
        {
            type.GetField(flag, Private).SetValue(null, false);
            foreach (string name in delegates)
                type.GetField(name, Private).SetValue(null, null);
        }

        private static int RaceRounds(Func<uint> call, Action reset)
        {
            int zeros = 0;
            for (int round = 0; round < Rounds; round++)
            {
                reset();
                using (var barrier = new Barrier(Threads))
                {
                var results = new uint[Threads];
                var threads = new Thread[Threads];
                for (int i = 0; i < Threads; i++)
                {
                    int index = i;
                    threads[i] = new Thread(delegate()
                    {
                        barrier.SignalAndWait();
                        results[index] = call();
                    });
                    threads[i].IsBackground = true;
                    threads[i].Start();
                }
                foreach (Thread thread in threads)
                {
                    // A timeout turns a deadlocked race into a named failure
                    // instead of a CI job that hangs until the platform kills it.
                    if (!thread.Join(30000))
                    {
                        Console.Error.WriteLine("FAIL: race thread did not finish in 30s");
                        return Threads;
                    }
                }
                foreach (uint result in results)
                {
                    if (result == 0)
                        zeros++;
                }
                }
            }
            return zeros;
        }

        private static int Fail(string what)
        {
            Console.Error.WriteLine("FAIL: " + what);
            return 1;
        }

        /// <summary>
        /// The resolver fields, as named in <see cref="Native"/>. One entry per
        /// lazy block: the "done" flag first, then the delegates it publishes.
        /// </summary>
        private static readonly string[][] Resolvers =
        {
            new[] { "_dpiResolved", "_getDpiForSystem", "_getDpiForWindow" },
            new[] { "_awarenessResolved", "_setAwarenessContext", "_setAwareness" },
            new[] { "_queryResolved", "_getThreadContext", "_getAwareness", "_contextsEqual" },
        };

        private static bool Near(float a, float b)
        {
            return Math.Abs(a - b) < 0.001f;
        }

        // Pure scaling logic: no window needed, and the shrink direction is the
        // one FitToDpi used to refuse (175% back to 100% did nothing).
        private static int ScaleTests()
        {
            int failed = 0;
            float ratio;
            if (!DpiScaledForm.TryComputeRatio(1.75f, 1f, out ratio) || !Near(ratio, 1.75f))
                failed += Fail("scale up 1.0 -> 1.75");
            if (!DpiScaledForm.TryComputeRatio(1f, 1.75f, out ratio) || !Near(ratio, 1f / 1.75f))
                failed += Fail("scale down 1.75 -> 1.0");
            if (DpiScaledForm.TryComputeRatio(1f, 1f, out ratio))
                failed += Fail("unchanged factor must not scale");
            if (DpiScaledForm.TryComputeRatio(1.75f, 1.75f, out ratio))
                failed += Fail("already-applied factor must not scale again");
            if (DpiScaledForm.TryComputeRatio(0f, 1f, out ratio))
                failed += Fail("zero factor must not scale");
            if (!Near(DpiScaledForm.FactorFromWParam(new IntPtr(168)), 1.75f))
                failed += Fail("WM_DPICHANGED wParam 168 -> 1.75");
            if (!Near(DpiScaledForm.FactorFromWParam(new IntPtr((168 << 16) | 168)), 1.75f))
                failed += Fail("WM_DPICHANGED wParam packed -> 1.75");
            if (DpiScaledForm.FactorFromWParam(IntPtr.Zero) != 0f)
                failed += Fail("WM_DPICHANGED wParam 0 -> 0 (fall back to query)");
            if (failed == 0)
                Console.WriteLine("scale logic: PASS");
            return failed;
        }

        private static Process StartSleeper()
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c ping -n 60 127.0.0.1 >nul")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            return Process.Start(psi);
        }

        // Job behaviour: dispose kills the child, double dispose is harmless,
        // and Assign reports failure (instead of throwing) for a disposed job
        // and for a child that already exited.
        private static int JobTests()
        {
            int failed = 0;
            int error;

            using (var job = new KillOnCloseJob())
            {
                if (!job.IsValid)
                    failed += Fail("new job is not valid");

                Process child = StartSleeper();
                try
                {
                    if (job.Assign(child, out error))
                    {
                        if (error != 0 || job.LastError != 0)
                            failed += Fail("successful Assign left a stale error");
                        job.Dispose();
                        if (!child.WaitForExit(10000))
                            failed += Fail("disposing the job did not kill the child");
                    }
                    else
                    {
                        // A host job without breakaway/nesting rights can refuse
                        // assignment; that is the documented best-effort case, not
                        // a regression, but the error must be reported.
                        Console.WriteLine("SKIP: Assign refused (Win32 " + error
                            + "); kill-on-close not exercised on this host");
                        if (error == 0)
                            failed += Fail("refused Assign reported no error");
                        if (!child.HasExited)
                            child.Kill();
                    }
                }
                finally
                {
                    child.Dispose();
                }

                if (job.IsValid)
                    failed += Fail("disposed job still reports valid");
                job.Dispose(); // second dispose must be a no-op

                Process late = StartSleeper();
                try
                {
                    if (job.Assign(late, out error) || error == 0)
                        failed += Fail("Assign after Dispose must fail with an error");
                    if (!late.HasExited)
                        late.Kill();
                }
                finally
                {
                    late.Dispose();
                }
            }

            using (var job = new KillOnCloseJob())
            {
                Process exited = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                exited.WaitForExit(10000);
                exited.Dispose();
                // A disposed/exited child returns false; it must not throw.
                if (job.Assign(exited, out error) || error == 0)
                    failed += Fail("Assign of an exited/disposed child must fail with an error");
            }

            if (failed == 0)
                Console.WriteLine("job behaviour: PASS");
            return failed;
        }

        public static int Main()
        {
            int behaviourFailed = ScaleTests() + JobTests();
            if (behaviourFailed != 0)
                return 1;

            Type native = typeof(Native);

            // The race is only meaningful on a build that actually has the API;
            // on Windows 7 SystemDpi() answering 0 is the documented fallback.
            if (!Native.DpiApiAvailable)
            {
                Console.WriteLine("SKIP: this Windows build has no GetDpiForSystem");
                return 0;
            }

            uint reference = Native.SystemDpi();
            if (reference == 0)
                return Fail("SystemDpi() is 0 on a system that has the API");
            Console.WriteLine("system DPI = " + reference);

            // What each resolver should have published once it is done.
            Func<int, bool> published = delegate(int which)
            {
                switch (which)
                {
                    case 0: return native.GetField("_getDpiForSystem", Private).GetValue(null) != null;
                    case 1: return native.GetField("_setAwarenessContext", Private).GetValue(null) != null;
                    default: return native.GetField("_getThreadContext", Private).GetValue(null) != null;
                }
            };

            // The calls that force each resolver, and the value a caller gets when it
            // runs before the delegates exist.
            Func<int, uint> trigger = delegate(int which)
            {
                switch (which)
                {
                    case 0: return Native.SystemDpi();
                    case 1:
                        Native.SetProcessDpiAwarenessContext(-4);
                        return 1u;
                    default: return Native.CurrentAwareness() == "unknown" ? 0u : 1u;
                }
            };

            string[] names = { "ResolveDpi", "ResolveAwareness", "ResolveQuery" };
            int failed = 0;
            for (int which = 0; which < Resolvers.Length; which++)
            {
                string[] fields = Resolvers[which];
                int index = which;
                int zeros = RaceRounds(
                    delegate
                    {
                        uint value = trigger(index);
                        // A caller that got through the resolver must find it complete.
                        // This is what catches the publish-order bug even when the
                        // raced call happens to return a usable value.
                        if (!published(index))
                            return 0;
                        return value;
                    },
                    delegate
                    {
                        Reset(native, fields[0],
                              fields[1], fields[2],
                              fields.Length > 3 ? fields[3] : fields[1]);
                    });

                Console.WriteLine("{0} race: {1} of {2} calls saw an unfinished resolver",
                                  names[which], zeros, Threads * Rounds);
                if (zeros != 0)
                {
                    // Report every resolver, not just the first one that breaks:
                    // the three blocks are copies of each other, and a fix that
                    // covers one of them is not a fix.
                    Console.Error.WriteLine("FAIL: " + names[which]
                        + " publishes its done flag before its delegates: " + zeros
                        + " of " + (Threads * Rounds) + " racing calls found it marked "
                        + "complete while still incomplete");
                    failed++;
                }
            }

            if (failed != 0)
                return 1;

            Console.WriteLine("PASS");
            return 0;
        }
    }
}
