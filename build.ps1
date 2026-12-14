# Builds samples\SampleForm.cs with the csc.exe that ships with Windows.
# No SDK, no NuGet: .NET Framework 4.0 is enough.
#
#   .\build.ps1          build the sample
#   .\build.ps1 -Test    also compile and run tests\DpiRaceTest.cs
param(
    [switch]$Test
)
$ErrorActionPreference = 'Stop'
# 64-bit first, then 32-bit: Framework64 does not exist on 32-bit Windows, and this
# script used to throw there even though the Framework compiler was right next door.
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path $csc)) { throw "csc.exe not found (looked in Framework64 and Framework)" }

$out = Join-Path $PSScriptRoot 'build\SampleForm.exe'
New-Item -ItemType Directory -Force -Path (Split-Path $out) | Out-Null

& $csc /nologo /warnaserror /platform:anycpu /optimize+ /target:winexe /out:$out `
    /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    (Join-Path $PSScriptRoot 'src\Native.cs') `
    (Join-Path $PSScriptRoot 'src\DpiScaledForm.cs') `
    (Join-Path $PSScriptRoot 'src\KillOnCloseJob.cs') `
    (Join-Path $PSScriptRoot 'src\DpiAwareness.cs') `
    (Join-Path $PSScriptRoot 'samples\SampleForm.cs')

if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }
Write-Host "built $out"

if ($Test) {
    # The lazy resolver in src\Native.cs is the one piece of this repo with a
    # failure mode that does not throw: a raced first call answers 0 DPI, the
    # form falls back to factor 1.0, and nothing is logged. It needs a real
    # multi-threaded run to show up, so it gets a console program of its own.
    $testOut = Join-Path $PSScriptRoot 'build\DpiRaceTest.exe'
    & $csc /nologo /warnaserror /platform:anycpu /target:exe /out:$testOut `
        /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll `
        (Join-Path $PSScriptRoot 'tests\DpiRaceTest.cs') `
        (Join-Path $PSScriptRoot 'src\Native.cs') `
        (Join-Path $PSScriptRoot 'src\DpiScaledForm.cs') `
        (Join-Path $PSScriptRoot 'src\KillOnCloseJob.cs') `
        (Join-Path $PSScriptRoot 'src\DpiAwareness.cs')

    if ($LASTEXITCODE -ne 0) { throw "csc failed to build the race test (exit $LASTEXITCODE)" }
    & $testOut
    if ($LASTEXITCODE -ne 0) { throw "tests\DpiRaceTest.cs failed with exit code $LASTEXITCODE" }
    Write-Host "tests passed"
}
