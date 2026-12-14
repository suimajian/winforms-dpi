# winforms-dpi

Three small C# helpers for the problems that only show up when a .NET Framework
WinForms app meets a high-DPI monitor, plus the reason each one exists.

| File | What it fixes |
| --- | --- |
| `src/DpiScaledForm.cs` | a form that never scales its own pixel constants at 125%+, and stays sharp when moved between monitors |
| `src/DpiAwareness.cs` | per-monitor awareness without adding a manifest |
| `src/KillOnCloseJob.cs` | a child process that survives the shell being killed |
| `samples/SampleForm.cs` | both together, small enough to run |
| `tests/DpiRaceTest.cs` | the lazy DPI resolver under concurrent first use, plus job/scale behaviour (`build.ps1 -Test`) |

Targets .NET Framework 4.0+ (compiles with the `csc.exe` that ships with Windows). The DPI API itself — `GetDpiForWindow` / `GetDpiForSystem` — only exists from **Windows 10 1607**; on Windows 7/8.1 the helpers resolve it at runtime, find nothing, and fall back to 96 DPI, so the form simply does not scale instead of throwing `EntryPointNotFoundException` at first paint.

## Getting it

**There is no NuGet package and no binary release.** These are three source files
you copy into your project (or link from a clone) — a NuGet package would have to
pick a target framework and a strong name for you, and neither is needed to call
`GetProcAddress`.

Fastest route, about a minute: [download the source zip from the v0.1.4
release](https://github.com/suimajian/winforms-dpi/releases/download/v0.1.4/winforms-dpi-0.1.4.zip),
unzip it, and run `build.ps1` — that compiles the sample with the in-box `csc`,
so there is no SDK, NuGet restore or MSBuild step involved:

```powershell
Expand-Archive winforms-dpi-0.1.4.zip -DestinationPath .
powershell -ExecutionPolicy Bypass -File .\winforms-dpi\build.ps1
```

Or clone, if you would rather track changes:

```powershell
git clone https://github.com/suimajian/winforms-dpi
Copy-Item winforms-dpi\src\*.cs <your-project>\
```

## 1. Text is clipped at 150% and above

The symptom is not "small text". It is a label with `Height = 20` rendering a
font that is now 26px tall: the glyphs get sliced, and `AutoEllipsis` does not
help because the problem is height, not width.

The usual advice is `AutoScaleMode = AutoScaleMode.Dpi`. It does nothing here.
In a .NET Framework process that is not per-monitor aware, WinForms asks Windows
for the DPI and gets a virtualized answer:

```csharp
// DPI-unaware process on a 175% display
GetDpiForSystem();      // 96  <- wrong, and AutoScaleMode.Dpi trusts it
Control.DeviceDpi;      // 96
```

Windows then bitmap-stretches the whole window, so the app looks blurry *and*
the layout is still computed at 100%. `DpiScaledForm` asks the window directly,
after the handle exists, and scales once:

```csharp
public class MainForm : DpiScaledForm
{
    // The unscaled (100%) width. OnScaled fires again on every DPI change with
    // the absolute factor, so always derive from the base value: multiplying
    // the current width would compound the factor on each monitor move.
    private const int NameColumnBaseWidth = 180;

    protected override void OnScaled(float factor)
    {
        // pixel arithmetic WinForms cannot scale for you
        _grid.Columns["name"].Width = (int)Math.Round(NameColumnBaseWidth * factor);
    }
}
```

Declare DPI awareness first (`DpiAwareness.EnablePerMonitor()`, or a manifest) —
otherwise Windows keeps reporting 96 to the process and no scaling code can
help. The sample calls `EnablePerMonitor()` for that reason.

### Per-monitor, if you ask for it

`DpiScaledForm` scales once in `OnShown` and again on every `WM_DPICHANGED`, so
dragging the window to a monitor with a different scale keeps the layout sharp
instead of letting Windows bitmap-stretch it. It tracks the factor it has already
applied, so neither path can apply the same factor twice, and `OnScaled` only
fires when a scale actually happened — a spurious `WM_DPICHANGED` for an unchanged
DPI would otherwise make the usual `Width * factor` fix-up compound the factor on
every message. The message only arrives if the process is per-monitor aware, which
needs one call before any window exists:

```csharp
[STAThread]
static void Main()
{
    DpiAwareness.EnablePerMonitor();   // v2 → per-monitor → system, runtime-resolved
    Application.Run(new MainForm());
}
```

A manifest with `dpiAwareness = PerMonitorV2` is better when you can add one: it
takes effect before the runtime starts, while this call happens after. What this
does *not* do is scale fonts — only the layout; WinForms already renders text at
the monitor's DPI once the process is aware.

## 2. The worker outlives the shell

`Process.Kill()` in a `finally` block covers the polite exit. It does not cover
Task Manager, a crash, or a hard shutdown: the child keeps running, holds the
port, and the next launch fails with "port already in use" or a locked file.

```csharp
_job = new KillOnCloseJob();          // keep alive for the process lifetime
var child = Process.Start("worker.exe");
_job.Assign(child);                   // assign before the child spawns its own
```

The job carries `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`, so when the last handle
closes — including because the shell died — the kernel terminates everything
assigned to it. Dispose kills the children on purpose; that is the point.
`Assign` returns false when the assignment is refused, which happens when the
shell is itself inside a job that does not allow nesting (Windows 7, or a host
that created its job without `JOB_OBJECT_LIMIT_BREAKAWAY_OK`); the child then
runs unmanaged, so decide whether that is acceptable before ignoring the result.
`Assign(child, out error)` and `LastError` give the Win32 reason, and a child
that already exited returns false instead of throwing.

## Build the sample

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

It invokes the in-box compiler, so no SDK or NuGet is involved:

```
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
```

Add `-Test` to compile and run `tests/DpiRaceTest.cs` as well:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1 -Test
```

That test exists for one specific failure, because it is the only one in this
repo that cannot throw: the DPI entry points are resolved lazily on first use, and
a resolver that published its "done" flag before its delegates left a second
thread calling a null delegate — `SystemDpi()` answered `0`, `DpiFactor` fell back
to `1.0`, and the form simply did not scale. 64 threads racing the first call hit
it 303 times in 12800 before the fix. The same shape appeared in all three
resolvers (303 / 177 / 313 of 12800); each now uses a double-checked lock with a
`volatile` flag, and the test races each one. The `volatile` is load-bearing on
its own: without it the ECMA CLI memory model allows a thread to observe the flag
as set while the delegates it guards are still null, which is the same null
delegate again — x86/x64 store buffers happen to hide it, ARM64 does not.

On a 175% display the sample reports `DPI 168 - factor 1.75` and scales its
client area to 735×350 instead of 420×200:

![sample at 175%](docs/sample-175.png)

To reproduce: Settings → Display → Scale → 175%, sign out or restart the shell,
then run `build\SampleForm.exe`. At 100% the label reads `factor 1.00` and the
window stays 420×200 — which is also why a reviewer on a 100% machine cannot see
the scaling branch at all.

## Scope and non-goals

- **One scale, applied at startup, plus `WM_DPICHANGED`.** There is no continuous
  per-control re-layout while dragging a window between monitors, and no
  `TableLayoutPanel` re-arranging — that is WinForms' job once the form is the
  right size. Both paths share one "factor already applied" value, so a
  `WM_DPICHANGED` that arrives before `OnShown` (a window created on the second
  monitor) cannot make `OnShown` apply the absolute factor a second time.
- **DPI awareness is your call.** Call `DpiAwareness.EnablePerMonitor()` (or ship a
  manifest) before creating any window. Without it Windows virtualizes the app,
  `GetDpiForSystem()` answers 96, and the scaling code correctly does nothing —
  the sample printed exactly that on its first run.
- **`DpiAwareness.Level` tells you what you got, even when the call returns false.**
  Once awareness is set — by a manifest, by the host process, or by an earlier
  call — Windows refuses to change it, so every setter fails. `EnablePerMonitor()`
  then queries `GetThreadDpiAwarenessContext()` and reports the real level, and
  returns true when that level is per-monitor. It does not trust
  `SetProcessDPIAware()`: on Windows 11 that call returns TRUE for a process that
  is already per-monitor aware and changes nothing (verified: TRUE with
  `GetLastError() == ERROR_ACCESS_DENIED`).
- **Windows only, and per-monitor v2 needs Windows 10 1703+** (`GetDpiForWindow`
  itself arrived in 1607). On Windows 7/8.1
  the entry points are resolved with `GetProcAddress` and step down to system
  awareness instead of throwing `EntryPointNotFoundException`.
- **Column widths are not automatic.** Override `OnScaled(float factor)` and set
  list/ListView widths from the base size (`Math.Round(base * factor)`), not by
  multiplying the current width — otherwise moving between monitors compounds the
  factor.
- **`KillOnCloseJob` kills the process tree you assign.** Re-parenting does not
  escape a job; only a process created with `CREATE_BREAKAWAY_FROM_JOB` (when the
  job allows breakaway, which this one does not request) or started outside the
  job — for example by a Windows service — stays outside. This is not a sandbox.
  Assignment is best-effort by construction: `Assign` has to run after
  `Process.Start`, so anything the child spawns in the gap between those two lines
  is outside the job. For a child that spawns immediately, create it suspended
  (`CREATE_SUSPENDED`), assign it, then `ResumeThread`.

## Licence

MIT.
