# One local check before a commit (product quality, Phase 5; audit 04): builds the solution and runs the five test executables directly (dotnet test has
# reported "zero tests" in some sessions), then prints one line per project and exits 1 if anything failed. Read-only on the PC: the tests use FakeWindows and
# temporary folders. -Release builds and tests the Release configuration too (some GPU tests count only there). -UiNames also runs tools\check-ui-names.ps1
# in English and Russian, which starts the Debug app with --no-elevate and walks its pages (close Mesura first; nothing is applied).
#
#   powershell -ExecutionPolicy Bypass -File tools\ci.ps1 [-Release] [-UiNames]
param(
  [switch]$Release,
  [switch]$UiNames
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$failed = $false
$summary = New-Object System.Collections.Generic.List[string]

function Invoke-Build([string]$configuration) {
  & dotnet build (Join-Path $repo 'Mesura.slnx') -c $configuration -nologo -v q
  if ($LASTEXITCODE -ne 0) { throw "The $configuration build failed." }
}

function Invoke-Tests([string]$configuration) {
  $projects = @(
    @{ Name = 'Mesura.Core.Tests'; Tfm = 'net10.0' },
    @{ Name = 'Mesura.Platform.Tests'; Tfm = 'net10.0-windows' },
    @{ Name = 'Mesura.Setup.Tests'; Tfm = 'net10.0-windows' },
    @{ Name = 'Mesura.Updating.Tests'; Tfm = 'net10.0-windows' },
    @{ Name = 'Mesura.App.Tests'; Tfm = 'net10.0-windows' }
  )
  foreach ($p in $projects) {
    $exe = Join-Path $repo "tests\$($p.Name)\bin\$configuration\$($p.Tfm)\$($p.Name).exe"
    if (-not (Test-Path $exe)) { $script:failed = $true; $script:summary.Add("FAIL  $configuration $($p.Name): not built ($exe)"); continue }
    # Windows PowerShell 5.1 turns a native program's stderr into errors; the exit code and the summary line are what count.
    $ErrorActionPreference = 'Continue'
    $out = & $exe -noColor 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    $line = @($out | Where-Object { $_ -match 'Total:\s*\d+' }) | Select-Object -Last 1
    if ($code -ne 0 -or -not $line -or $line -notmatch 'Failed:\s*0\b' -or $line -notmatch 'Errors:\s*0\b') {
      $script:failed = $true
      $out | Where-Object { $_ -match '\[FAIL\]' } | Select-Object -First 20 | ForEach-Object { Write-Host "      $_" -ForegroundColor Red }
      $what = if ($line) { $line.Trim() } else { $p.Name }
      $script:summary.Add("FAIL  $configuration $what (exit $code)")
    }
    else {
      $script:summary.Add("PASS  $configuration $($line.Trim())")
    }
  }
}

Invoke-Build 'Debug'
Invoke-Tests 'Debug'
if ($Release) {
  Invoke-Build 'Release'
  Invoke-Tests 'Release'
}

if ($UiNames) {
  $app = Join-Path $repo 'src\Mesura.App\bin\Debug\net10.0-windows\win-x64\Mesura.exe'
  foreach ($lang in 'en', 'ru') {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check-ui-names.ps1') -Exe $app -Lang $lang
    if ($LASTEXITCODE -ne 0) { $failed = $true; $summary.Add("FAIL  accessible names ($lang)") } else { $summary.Add("PASS  accessible names ($lang)") }
  }
}

Write-Host ''
$summary | ForEach-Object { Write-Host $_ -ForegroundColor $(if ($_ -like 'PASS*') { 'Green' } else { 'Red' }) }
if ($failed) { exit 1 }
