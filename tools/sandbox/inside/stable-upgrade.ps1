# Inside Windows Sandbox: the 1.0.0 Stable installer replaces both an installed 0.9.0 and an installed 1.0.0-rc1, its Russian transform works, and the installed Release
# build ignores MESURA_EXPERIMENTAL (owner, 2026-12-14; OD-5).
# The packages folder holds a\ (0.9.0: build.json, Mesura-0.9.0-x64.msi), b\ (Stable: build.json, Mesura-1.0.0-x64.msi), c\ (1.0.0-rc1: build.json, Mesura-1.0.0-rc1-x64.msi)
# and packages.json naming the older and newer MSIs.
#
#   1. The package: one MSI, template x64;1033,1049, the Russian transform inside.
#   2. 1.0.0-rc1 installed for every user, then Stable over it: exactly one product, Stable's version and files (the RC is 1.0.0.1 and Stable 1.0.0.0; Windows Installer compares
#      three fields, so they are the same version and AllowSameVersionUpgrades makes Stable replace the RC).
#   3. With MESURA_EXPERIMENTAL=all the installed command line still refuses every held-back write (exit 2, the held-back sentence), names no switch, and the held-back operations
#      are not in its catalog.
#   4. Stable with TRANSFORMS=:1049: the language value is ru. Uninstall.
#   5. 0.9.0 per user with a recorded change, Stable over it: one product, data byte for byte, the 0.9.0 run listed and undone; 0.9.0 over Stable is refused.
# Sandbox only. Nothing here runs on the PC you use.
. 'C:\Host\tools\sandbox\inside\common.ps1'
Say "== stable-upgrade $(Get-Date -Format s) on $env:COMPUTERNAME as $env:USERNAME (admin: $(Is-Admin)); Windows display language $((Get-UICulture).Name)"
$stable = Package 'newer'; $oldMsi = Package 'older'
$rc = Get-ChildItem 'C:\Host\packages\c' -Filter 'Mesura-*-x64.msi' -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
$stableInfo = Get-Content -Raw (Join-Path (Split-Path $stable) 'build.json') | ConvertFrom-Json
$oldInfo = Get-Content -Raw (Join-Path (Split-Path $oldMsi) 'build.json') | ConvertFrom-Json
$rcInfo = if ($rc) { Get-Content -Raw 'C:\Host\packages\c\build.json' | ConvertFrom-Json } else { $null }
Info 'stable' "$($stableInfo.version), $([IO.Path]::GetFileName($stable)), SHA-256 $((Get-FileHash $stable -Algorithm SHA256).Hash)"
Info 'release candidate' $(if ($rc) { "$($rcInfo.version), $([IO.Path]::GetFileName($rc))" } else { 'not given (no c\ folder): the 1.0.0-rc1 -> Stable part is Not run' })
Info 'older release' "$($oldInfo.version), $([IO.Path]::GetFileName($oldMsi))"
Check 'exactly one MSI in the Stable folder' (@(Get-ChildItem (Split-Path $stable) -Filter '*.msi').Count -eq 1)
Remove-All
$machineKey = 'HKLM:\Software\Mesura'
function Language { (Get-ItemProperty $machineKey -ErrorAction SilentlyContinue).Language }
function Machine { try { Get-ItemProperty $machineKey -ErrorAction Stop } catch { $null } }

# ---- 1. the package ----
$wi = New-Object -ComObject WindowsInstaller.Installer
$db = $wi.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $wi, [object[]]@([string]$stable, [int]0))
$si = $db.GetType().InvokeMember('SummaryInformation', 'GetProperty', $null, $db, @(0))
$template = $si.GetType().InvokeMember('Property', 'GetProperty', $null, $si, @(7))
$view = $db.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $db, @('SELECT `Name` FROM `_Storages`')); [void]$view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
$storages = @(); while ($r = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)) { $storages += $r.GetType().InvokeMember('StringData', 'GetProperty', $null, $r, @(1)) }
[void]$view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
[void][Runtime.InteropServices.Marshal]::ReleaseComObject($db)
Check '[package] one MSI for both languages: template x64;1033,1049 and the Russian transform inside' ($template -eq 'x64;1033,1049' -and $storages -contains '1049') "template '$template', sub-storages $($storages -join ',')"

# ---- 2. 1.0.0-rc1 -> Stable, for every user ----
if ($rc) {
  $code = Msi @('/i', "`"$rc`"", 'ALLUSERS=1')
  Check '[rc1] 1.0.0-rc1 installs for every user' ($code -eq 0 -and (Machine).Version -eq $rcInfo.version) "exit $code, $((Machine).Version)"
  $code = Msi @('/i', "`"$stable`"", 'ALLUSERS=1', '/l*v', '"C:\Host\out\msi-rc-to-stable.log"')
  Check '[rc1 -> stable] Stable installs over the release candidate' ($code -eq 0 -and (Machine).Version -eq $stableInfo.version) "exit $code, $((Machine).Version)"
  Check '[rc1 -> stable] exactly one Mesura product is registered, at 1.0.0.0' (@(Products).Count -eq 1 -and (@(Products)[0].Version -eq '1.0.0.0')) "$(@(Products) | ForEach-Object { "$($_.Version) $($_.Code)" })"
  Check '[rc1 -> stable] the installed program is Stable (hashes equal the build record)' ((Get-FileHash (Join-Path $pf 'Mesura.exe') -Algorithm SHA256).Hash -eq $stableInfo.sha256.app -and (Get-FileHash (Join-Path $pf 'cli\mesura.exe') -Algorithm SHA256).Hash -eq $stableInfo.sha256.cli)
  $exeVersion = (Get-Item (Join-Path $pf 'Mesura.exe')).VersionInfo.ProductVersion
  Check '[rc1 -> stable] the program says it is 1.0.0, not the release candidate' ($exeVersion -like '1.0.0+*' -and $exeVersion -notlike '*rc*') "$exeVersion"
} else {
  $code = Msi @('/i', "`"$stable`"", 'ALLUSERS=1')
  Check '[stable] installs for every user' ($code -eq 0 -and (Machine).Version -eq $stableInfo.version) "exit $code, $((Machine).Version)"
}

# ---- 3. the installed Release build ignores MESURA_EXPERIMENTAL ----
$cli = Join-Path $pf 'cli\mesura.exe'
$env:MESURA_EXPERIMENTAL = 'all'
$env:MESURA_DATA_DIR = 'C:\stable-lock-data'
New-Item -ItemType Directory -Force $env:MESURA_DATA_DIR | Out-Null
foreach ($args0 in @(@('gpu', 'nvidia', 'set', 'power-mode', 'PREFER_MAX', '--apply'), @('gpu', 'nvidia', 'set', 'low-latency', '1', '--apply'), @('gpu', 'amd', 'set', 'antilag', 'on', '--apply'),
    @('gpu', 'amd', 'set', 'sam', 'on', '--apply'), @('gpu', 'amd', 'set', 'freesync', 'on', '--display', '0', '--apply'), @('gpu', 'amd', 'set', 'frtc', 'on', '--fps', '138', '--apply'))) {
  $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
  $text = (& $cli @args0 2>&1 | ForEach-Object { "$_" }) -join ' '; $exit = $LASTEXITCODE
  $ErrorActionPreference = $old
  $text = $text -replace '\s+', ' '   # the console wraps a long error line; compare the words, not the layout
  Add-Content -Path 'C:\Host\out\lock-texts.txt' -Value "mesura $($args0 -join ' ') -> exit $exit`r`n$text`r`n" -Encoding UTF8
  Check "[lock] MESURA_EXPERIMENTAL=all: mesura $($args0 -join ' ') is still held back" ($exit -eq 2 -and $text -match 'held back in this build until it is validated on real hardware' -and $text -notmatch 'Experimental switches on') "exit $exit"
}
foreach ($id in 'gpu.nvidia-power-max', 'gpu.amd-anti-lag-on', 'display.windows-vrr-on') {
  $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
  $text = (& $cli windows show --id $id 2>&1 | Out-String); $exit = $LASTEXITCODE
  $ErrorActionPreference = $old
  Check "[lock] MESURA_EXPERIMENTAL=all: $id is not in the installed program's catalog (windows show refuses it as held back)" ($exit -eq 2 -and $text -match "'$([regex]::Escape($id))' is held back in this build" -and $text -notmatch 'Experimental switches on') "exit $exit"
}
Remove-Item Env:\MESURA_EXPERIMENTAL; Remove-Item Env:\MESURA_DATA_DIR
$leftovers = @(Get-ChildItem 'C:\stable-lock-data' -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notmatch '\\logs\\' })
Check '[lock] nothing was recorded by the refused writes' ($leftovers.Count -eq 0) "$($leftovers.FullName -join ', ')"
$code = Msi @('/x', "`"$stable`"")
Check '[stable] uninstalls' ($code -eq 0 -and -not (Products)) "exit $code"

# ---- 4. Russian ----
$code = Msi @('/i', "`"$stable`"", 'ALLUSERS=1', 'TRANSFORMS=:1049', '/l*v', '"C:\Host\out\msi-stable-ru.log"')
Check '[ru] Stable installs with the Russian transform (TRANSFORMS=:1049) and the language value is ru' ($code -eq 0 -and (Language) -eq 'ru') "exit $code, Language=$(Language)"
$code = Msi @('/x', "`"$stable`"")
Check '[ru] uninstalls' ($code -eq 0 -and -not (Products)) "exit $code"

# ---- 5. 0.9.0 -> Stable, per user ----
function Reg { try { Get-ItemProperty 'HKCU:\Software\Mesura' -ErrorAction Stop } catch { $null } }
function Hashes([string]$root) { $map = [ordered]@{}; foreach ($f in @(Get-ChildItem -LiteralPath $root -Recurse -File -ErrorAction SilentlyContinue | Sort-Object FullName)) { $map[$f.FullName.Substring($root.Length)] = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash }; $map }
$user = @('ALLUSERS=2', 'MSIINSTALLPERUSER=1')
$audio = 'HKCU:\Software\Microsoft\Multimedia\Audio'
function Ducking { (Get-ItemProperty -LiteralPath $audio -ErrorAction SilentlyContinue).UserDuckingPreference }
$code = Msi (@('/i', "`"$oldMsi`"") + $user)
$ucli = Join-Path $pu 'cli\mesura.exe'
Check '[0.9.0] the 0.9.0 release installs per user' ($code -eq 0 -and (Reg).Version -eq $oldInfo.version -and (Test-Path $ucli)) "exit $code, $((Reg).Version)"
if (Test-Path $ucli) {
  if (-not (Test-Path $audio)) { New-Item -Path $audio -Force | Out-Null }
  Set-ItemProperty -LiteralPath $audio -Name UserDuckingPreference -Value 1 -Type DWord
  $apply = RunCli $ucli @('windows', 'apply', '--id', 'audio.no-ducking', '--apply')
  $run = if ($apply -match 'history run ([0-9A-Za-z-]+)') { $Matches[1] } else { $null }
  Check '[0.9.0] the 0.9.0 command line applies a per-user change and records a run' ([bool]$run -and (Ducking) -eq 3) "run $run, value $(Ducking)"
  $before = Hashes $data
  $code = Msi (@('/i', "`"$stable`"") + $user)
  Check '[0.9.0 -> stable] Stable installs over 0.9.0' ($code -eq 0 -and (Reg).Version -eq $stableInfo.version) "exit $code, $((Reg).Version)"
  Check '[0.9.0 -> stable] exactly one Mesura product is registered' (@(Products).Count -eq 1) "$(@(Products) | ForEach-Object { $_.Version })"
  Check '[0.9.0 -> stable] the installed program is Stable (hash equals the build record)' ((Get-FileHash (Join-Path $pu 'Mesura.exe') -Algorithm SHA256).Hash -eq $stableInfo.sha256.app)
  $after = Hashes $data
  $changed = @($before.Keys | Where-Object { -not $after.Contains($_) -or $after[$_] -ne $before[$_] })
  Check '[data] every file 0.9.0 left is byte for byte the same after the update' ($changed.Count -eq 0) "changed or missing: $($changed -join ', ')"
  Check '[data] Stable lists the run 0.9.0 recorded (Activity)' ($run -and (RunCli $ucli @('history', 'list')) -like "*$run*")
  [void](RunCli $ucli @('windows', 'revert', '--run', $run, '--apply'))
  Check '[data] Stable undoes the 0.9.0 run: the value is back (read from the registry)' ((Ducking) -eq 1) "value $(Ducking)"
  $code = Msi (@('/i', "`"$oldMsi`"") + $user)
  Check '[downgrade] installing 0.9.0 over Stable is refused and leaves Stable' ($code -ne 0 -and (Reg).Version -eq $stableInfo.version) "exit $code, $((Reg).Version)"
}
Remove-All
Remove-ItemProperty -LiteralPath $audio -Name UserDuckingPreference -ErrorAction SilentlyContinue
Say "== stable-upgrade done $(Get-Date -Format s)"
