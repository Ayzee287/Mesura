# Builds the packages folder of the Windows Sandbox scenario nvpi-elevated from the CURRENT source:
#
#   <Out>\tests\              Mesura.Setup.Tests (Release), self-contained (the sandbox has no .NET)
#   <Out>\tests-updating\     Mesura.Updating.Tests (Release), self-contained
#   <Out>\nvpi-sample\        a genuine NVIDIA Profile Inspector 3.0.2.1 (-Sample; checked by SHA-256, never downloaded here)
#   <Out>\a\Mesura\           the published build whose command line runs nvpi-check (-Build: a folder made by tools\publish.ps1)
#   <Out>\packages.json
#
# The tests are published from a temporary copy of the tracked files: a self-contained publish for win-x64 would otherwise rewrite the repository's lock files. It installs nothing
# and runs no test on this PC.
#
#   powershell -ExecutionPolicy Bypass -File tools\sandbox\make-nvpi-packages.ps1 -Out <new folder> -Build <publish folder> [-Sample artifacts\sandbox\nvpi-sample]
param(
  [Parameter(Mandatory = $true)][string]$Out,
  [Parameter(Mandatory = $true)][string]$Build,
  [string]$Sample = ''
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path $Out) { throw "$Out exists: give a new folder." }
if (-not $Sample) { $Sample = Join-Path $repo 'artifacts\sandbox\nvpi-sample' }
$hash = (Get-FileHash (Join-Path $Sample 'nvidiaProfileInspector.exe') -Algorithm SHA256).Hash
if ($hash -ne '1EBD8129B3C564BF226291FB3344819FD59668066F0C5E03334A69A04A62859E') { throw "The sample is not NVIDIA Profile Inspector 3.0.2.1 ($hash)." }
$cli = Join-Path $Build 'Mesura\cli\mesura.exe'
if (-not (Test-Path $cli)) { throw "No $cli" }

New-Item -ItemType Directory -Force $Out | Out-Null
$copy = Join-Path ([IO.Path]::GetTempPath()) "mesura-nvpi-src-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
try {
  foreach ($f in @(git -C $repo -c core.quotepath=off ls-files)) {
    $from = Join-Path $repo $f
    if (-not (Test-Path -LiteralPath $from)) { continue }
    $to = Join-Path $copy $f
    New-Item -ItemType Directory -Force (Split-Path $to) | Out-Null
    Copy-Item -LiteralPath $from $to
  }
  foreach ($p in @(@('Mesura.Setup.Tests', 'tests'), @('Mesura.Updating.Tests', 'tests-updating'))) {
    & dotnet publish (Join-Path $copy "tests\$($p[0])\$($p[0]).csproj") -c Release -r win-x64 --self-contained true -p:RestoreLockedMode=false -o (Join-Path $Out $p[1]) -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "$($p[0]) did not publish" }
  }
}
finally { if (Test-Path $copy) { Remove-Item -LiteralPath $copy -Recurse -Force } }
Copy-Item -Recurse $Sample (Join-Path $Out 'nvpi-sample')
New-Item -ItemType Directory -Force (Join-Path $Out 'a') | Out-Null
Copy-Item -Recurse (Join-Path $Build 'Mesura') (Join-Path $Out 'a\Mesura')
[ordered]@{ cli = 'a\Mesura\cli\mesura.exe' } | ConvertTo-Json | Set-Content (Join-Path $Out 'packages.json') -Encoding UTF8
Write-Output "nvpi-elevated packages in $Out"
