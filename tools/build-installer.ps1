# Builds the Windows Installer package from a published build (docs/build-and-publish.md):
#
#   artifacts\current\Mesura-<version>-x64.msi       one package, English and Russian (1.0; until 0.9 there were two, -x64.msi and -x64-ru.msi)
#
# It installs nothing and changes nothing on this PC: it copies the files the installer carries into a payload folder, wraps the
# licence for the wizard, and runs the WiX build (the WiX SDK comes from NuGet, pinned in installer\Mesura.Installer.wixproj).
# Run tools\publish.ps1 first; this takes artifacts\current\Mesura as it is.
param(
  [string]$Out = '',
  [switch]$Sign,            # Authenticode-sign the MSIs (tools\sign-release.ps1) before make-release hashes them
  [string]$Thumbprint = '',
  [string]$PfxPath = '',
  [switch]$FailInstall   # a test-only package whose install fails after copying (proves the rollback); written as test-only\Mesura-<v>-x64-FAILTEST.msi (never beside the installers that are published)
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$current = if ($Out) { $Out } else { Join-Path $repo 'artifacts\current' }
$app = Join-Path $current 'Mesura'
if (-not (Test-Path (Join-Path $app 'Mesura.exe'))) { throw "No published build in $app. Run tools\publish.ps1 first." }

$info = Get-Content -Raw (Join-Path $current 'build.json') | ConvertFrom-Json
$stamp = $info.version                                  # 0.3.0-rc1 or 0.3.0
$parts = $stamp -split '-', 2
$numbers = $parts[0].Split('.')
$rc = if ($parts.Count -gt 1 -and $parts[1] -match '(\d+)$') { [int]$Matches[1] } else { 0 }
$msiVersion = '{0}.{1}.{2}.{3}' -f $numbers[0], $numbers[1], $(if ($numbers.Count -gt 2) { $numbers[2] } else { 0 }), $rc

# The payload: what is installed, nothing more. The tester scripts and their notes stay in the portable zip.
$payload = Join-Path $current 'installer-payload'
if (Test-Path $payload) { Remove-Item -Recurse -Force $payload }
New-Item -ItemType Directory -Path $payload, (Join-Path $payload 'cli') | Out-Null
$files = @('Mesura.exe', 'PenImc_cor3.dll', 'PresentationNative_cor3.dll', 'vcruntime140_cor3.dll', 'wpfgfx_cor3.dll', 'D3DCompiler_47_cor3.dll', 'LICENSE', 'THIRD-PARTY-NOTICES.md', 'README.md', 'CHANGELOG.md')
foreach ($f in $files) { Copy-Item -LiteralPath (Join-Path $app $f) -Destination $payload }
Copy-Item -LiteralPath (Join-Path $app 'cli\mesura.exe') -Destination (Join-Path $payload 'cli')

# The wizard shows the licence as RTF.
$license = (Get-Content -Raw -Encoding UTF8 (Join-Path $repo 'LICENSE')) -replace '\\', '\\' -replace '\{', '\{' -replace '\}', '\}' -replace "`r?`n", "\par`r`n"
$rtf = Join-Path $current 'installer-license.rtf'
[IO.File]::WriteAllText($rtf, "{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\fs18 $license}", [Text.Encoding]::ASCII)

$wixout = Join-Path $current 'installer-build'
# One ProductCode for both language builds of this package (a new one each build, as WiX's default "*" gave): the Russian transform must not change it.
$productCode = [guid]::NewGuid().ToString('B').ToUpperInvariant()
if (Test-Path $wixout) { Remove-Item -Recurse -Force $wixout }
# A WiX build is incremental and does not notice a changed property (version, FailInstall): always start clean.
foreach ($d in 'installer\obj', 'installer\bin') { $full = Join-Path $repo $d; if (Test-Path $full) { Remove-Item -Recurse -Force $full } }
dotnet build (Join-Path $repo 'installer\Mesura.Installer.wixproj') -c Release -v:q --nologo `
  "-p:PayloadDir=$payload" "-p:LicenseRtf=$rtf" "-p:IconFile=$(Join-Path $repo 'src\Mesura.App\Assets\mesura.ico')" `
  "-p:FailInstall=$(if ($FailInstall) { 1 } else { 0 })" "-p:MsiProductVersion=$msiVersion" "-p:ProductCode=$productCode" "-p:AppVersion=$stamp" "-p:OutputPath=$wixout\"
if ($LASTEXITCODE -ne 0) { throw 'Building the installer failed.' }

# One package for both languages (1.0): the English build is the package; the Russian build becomes a language transform embedded in it (a sub-storage named
# 1049) and the package's template lists both languages ("x64;1033,1049"). Windows Installer then applies the Russian transform by itself when the user's
# language ID is Russian (UserLanguageID; in Windows Sandbox it followed the user's regional format, not the display language), and the wizard, the shortcut texts and the installer's "Language" value are Russian; otherwise English. TRANSFORMS=:1049 (or
# :1033) on the command line forces one. Both builds share one ProductCode (passed above), so the transform changes only texts and the language.
$en = Get-ChildItem -Recurse -Path $wixout -Filter 'Mesura-*.msi' | Where-Object { $_.Directory.Name -eq 'en-US' } | Select-Object -First 1
$ru = Get-ChildItem -Recurse -Path $wixout -Filter 'Mesura-*.msi' | Where-Object { $_.Directory.Name -eq 'ru-RU' } | Select-Object -First 1
if (-not $en -or -not $ru) { throw 'The en-US or ru-RU package wasn''t built.' }
$targetFolder = if ($FailInstall) { New-Item -ItemType Directory -Force -Path (Join-Path $current 'test-only') | Select-Object -ExpandProperty FullName } else { $current }
$target = Join-Path $targetFolder "Mesura-$stamp-x64$(if ($FailInstall) { '-FAILTEST' }).msi"
Copy-Item -LiteralPath $en.FullName -Destination $target -Force
$mst = Join-Path $wixout 'ru-RU.mst'

# The Windows Installer automation objects have no type library PowerShell can bind to, so every call goes through InvokeMember, with PowerShell's wrappers taken off.
function Get-Bare($value) { if ($value -is [System.Management.Automation.PSObject]) { $value.psobject.BaseObject } else { $value } }
function Invoke-Member($object, [string]$name, [Reflection.BindingFlags]$kind, [object[]]$arguments) { $o = Get-Bare $object; $o.GetType().InvokeMember($name, $kind, $null, $o, [object[]]@($arguments | ForEach-Object { Get-Bare $_ })) }
function Invoke-Com($object, [string]$name, [object[]]$arguments = @()) { Invoke-Member $object $name ([Reflection.BindingFlags]::InvokeMethod) $arguments }
function Get-ComProperty($object, [string]$name, [object[]]$arguments = @()) { Invoke-Member $object $name ([Reflection.BindingFlags]::GetProperty) $arguments }
function Set-ComProperty($object, [string]$name, [object[]]$arguments) { [void](Invoke-Member $object $name ([Reflection.BindingFlags]::SetProperty) $arguments) }
function Get-MsiValue($database, [string]$query) {
  $view = Invoke-Com $database 'OpenView' @($query); [void](Invoke-Com $view 'Execute')
  $record = Invoke-Com $view 'Fetch'; $value = if ($record) { Get-ComProperty $record 'StringData' @(1) } else { $null }
  [void](Invoke-Com $view 'Close'); $value
}
$installer = New-Object -ComObject WindowsInstaller.Installer
$base = Invoke-Com $installer 'OpenDatabase' @($target, 1)          # transact
$russian = Invoke-Com $installer 'OpenDatabase' @($ru.FullName, 0)  # read only
foreach ($p in 'ProductCode', 'UpgradeCode', 'ProductVersion') {
  $a = Get-MsiValue $base "SELECT ``Value`` FROM ``Property`` WHERE ``Property``='$p'"; $b = Get-MsiValue $russian "SELECT ``Value`` FROM ``Property`` WHERE ``Property``='$p'"
  if ($a -ne $b) { throw "The English and Russian builds differ in $p ($a, $b): they can't be one package." }
}
[void](Invoke-Com $russian 'GenerateTransform' @($base, $mst))
[void](Invoke-Com $russian 'CreateTransformSummaryInfo' @($base, $mst, 0, 0))
$storages = Invoke-Com $base 'OpenView' @('SELECT `Name`, `Data` FROM `_Storages`')
[void](Invoke-Com $storages 'Execute')
$record = Invoke-Com $installer 'CreateRecord' @(2)
Set-ComProperty $record 'StringData' @(1, '1049')
[void](Invoke-Com $record 'SetStream' @(2, $mst))
[void](Invoke-Com $storages 'Modify' @(3, $record))   # assign
[void](Invoke-Com $storages 'Close')
$summary = Get-ComProperty $base 'SummaryInformation' @(1)
Set-ComProperty $summary 'Property' @(7, 'x64;1033,1049')
[void](Invoke-Com $summary 'Persist')
[void](Invoke-Com $base 'Commit')
foreach ($o in $summary, $record, $storages, $base, $russian, $installer) { [void][Runtime.InteropServices.Marshal]::ReleaseComObject((Get-Bare $o)) }
[GC]::Collect(); [GC]::WaitForPendingFinalizers()
if ($Sign -and -not $FailInstall) { & (Join-Path $PSScriptRoot 'sign-release.ps1') -Path $target -Thumbprint $Thumbprint -PfxPath $PfxPath }
Write-Output ("{0}  {1:N1} MB (English and Russian)" -f $target, ((Get-Item $target).Length / 1MB))
Remove-Item -Recurse -Force $wixout, $rtf
