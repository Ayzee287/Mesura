# Builds the packages the Windows Sandbox scenarios need, from the CURRENT source, into a scratch folder (never into artifacts\current, which holds the published build):
#
#   <Out>\a\Mesura\...      the published app and CLI of this source, labelled "sandbox"
#   <Out>\a\Mesura-<v>-sandbox-x64.msi                            the older test package   (-OlderVersion, default the numbers of Directory.Build.props, e.g. 1.1.0)
#   <Out>\b\Mesura-<v2>-sandbox-x64.msi                           a newer test package     (-NewerVersion, default the older one with its patch number + 5)
#   <Out>\packages.json     the file names, for Start-MesuraSandbox.ps1
#
# It changes nothing on this PC apart from build output (and the installer\obj folder, which is not tracked). It installs nothing. The two packages differ in version, so they
# have different product codes: that is what the "move to the other kind of copy" scenarios need. Each is a build of its own, so their programs differ byte for byte (S0-06,
# 2026-12-18: b used to be a copy of a's files under another version, and no check could tell the old program from the new one, or a rollback from nothing having happened).
#
#   powershell -ExecutionPolicy Bypass -File tools\sandbox\make-test-packages.ps1 -Out <scratch folder> [-NewerVersion 0.4.9]
param(
  [Parameter(Mandatory = $true)][string]$Out,
  [string]$OlderVersion = '',
  [string]$NewerVersion = '',
  # D-105: builds that also trust the TEST update key, for the update-flow scenario (its manifests are signed by tools\e2e-update-stage.ps1 with the test key).
  [switch]$TestUpdateKey
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$Out = [IO.Path]::GetFullPath($Out)
foreach ($kept in 'current', 'previous') { if ($Out.StartsWith((Join-Path $repo "artifacts\$kept"), [StringComparison]::OrdinalIgnoreCase)) { throw "artifacts\$kept holds published builds: use another folder (artifacts\sandbox is fine)." } }
# The first PropertyGroup's Version (Directory.Build.props has a second, conditional group since 1.0.0).
if (-not $OlderVersion) { $OlderVersion = @(([xml](Get-Content (Join-Path $repo 'Directory.Build.props'))).Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0].Split('-')[0] }
if (-not $NewerVersion) { $p = $OlderVersion.Split('-')[0].Split('.'); $NewerVersion = "$($p[0]).$($p[1]).$([int]$p[2] + 5)" }
$a = Join-Path $Out 'a'; $b = Join-Path $Out 'b'
New-Item -ItemType Directory -Force $Out | Out-Null
foreach ($d in $a, $b) { if (Test-Path $d) { Remove-Item -Recurse -Force $d } }   # not made here: publish.ps1 makes them, and would put an empty one away as an earlier build in artifacts\previous

& (Join-Path $repo 'tools\publish.ps1') -Label 'sandbox' -Version $OlderVersion -Out $a -TestUpdateKey:$TestUpdateKey
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }
& (Join-Path $repo 'tools\build-installer.ps1') -Out $a
if ($LASTEXITCODE -ne 0) { throw 'installer build failed' }

# The newer package: its own build of the same source under the newer version.
& (Join-Path $repo 'tools\publish.ps1') -Label 'sandbox' -Version $NewerVersion -Out $b -TestUpdateKey:$TestUpdateKey
if ($LASTEXITCODE -ne 0) { throw 'second publish failed' }
foreach ($exe in 'Mesura\Mesura.exe', 'Mesura\cli\mesura.exe') {
  if ((Get-FileHash (Join-Path $a $exe) -Algorithm SHA256).Hash -eq (Get-FileHash (Join-Path $b $exe) -Algorithm SHA256).Hash) { throw "The two packages carry the same ${exe}: the checks could not tell the old program from the new one." }
}
& (Join-Path $repo 'tools\build-installer.ps1') -Out $b
if ($LASTEXITCODE -ne 0) { throw 'second installer build failed' }
# The test-only package whose install fails after copying (the rollback scenarios of tools\e2e-installer.ps1), beside the newer one in test-only\.
& (Join-Path $repo 'tools\build-installer.ps1') -Out $b -FailInstall
if ($LASTEXITCODE -ne 0) { throw 'failing test installer build failed' }

$names = [ordered]@{
  older = (Get-ChildItem $a -Filter 'Mesura-*-x64.msi' | Where-Object { $_.Name -notmatch '-ru' } | Select-Object -First 1).Name
  newer = (Get-ChildItem $b -Filter 'Mesura-*-x64.msi' | Where-Object { $_.Name -notmatch '-ru' } | Select-Object -First 1).Name
  cli   = 'a\Mesura\cli\mesura.exe'
}
$names | ConvertTo-Json | Set-Content (Join-Path $Out 'packages.json') -Encoding UTF8
Write-Output ("older {0}  newer {1}" -f $names.older, $names.newer)

