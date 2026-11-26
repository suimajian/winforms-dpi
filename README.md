# winforms-dpi

Three small C# helpers for the problems that only show up when a .NET Framework
WinForms app meets a high-DPI monitor, plus the reason each one exists.

| File | What it fixes |
| --- | --- |
| `src/DpiScaledForm.cs` | a form that never scales its own pixel constants at 125%+ |
| `src/KillOnCloseJob.cs` | a child process that survives the shell being killed |
| `samples/SampleForm.cs` | both together, small enough to run |

Targets .NET Framework 4.0+ (compiles with the `csc.exe` that ships with Windows).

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
    protected override void OnScaled(float factor)
    {
        // pixel arithmetic WinForms cannot scale for you
        _grid.Columns["name"].Width = (int)(_grid.Columns["name"].Width * factor);
    }
}
```

Declare DPI awareness first (`SetProcessDPIAware()`, or a manifest) — otherwise
Windows keeps reporting 96 to the process and no scaling code can help. The
sample calls it for that reason.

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

## Build the sample

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

It invokes the in-box compiler, so no SDK or NuGet is involved:

```
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
```

On a 175% display the sample reports `DPI 168 - factor 1.75` and scales its
client area to 735×350 instead of 420×200.

## Licence

MIT.
