# Builds samples\SampleForm.cs with the csc.exe that ships with Windows.
# No SDK, no NuGet: .NET Framework 4.0 is enough.
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "csc.exe not found at $csc" }

$out = Join-Path $PSScriptRoot 'build\SampleForm.exe'
New-Item -ItemType Directory -Force -Path (Split-Path $out) | Out-Null

& $csc /nologo /target:winexe /out:$out `
    /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    (Join-Path $PSScriptRoot 'src\Native.cs') `
    (Join-Path $PSScriptRoot 'src\DpiScaledForm.cs') `
    (Join-Path $PSScriptRoot 'src\KillOnCloseJob.cs') `
    (Join-Path $PSScriptRoot 'src\DpiAwareness.cs') `
    (Join-Path $PSScriptRoot 'samples\SampleForm.cs')

if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }
Write-Host "built $out"
