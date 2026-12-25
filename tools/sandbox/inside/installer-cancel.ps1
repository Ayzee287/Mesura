# Inside Windows Sandbox: Cancel in the installer, pressed for real (Preview Gate item 4; tools\e2e-installer.ps1 reports it as SKIP because it needs the windows).
#
#   1. The wizard (packages b\): opened, Cancel on its first page, "Yes" to the question, Finish. Nothing may be installed.
#   2. Cancel in the middle of a first install (msiexec /qb, whose progress window has a Cancel button), pressed once the installer has begun writing the program's files.
#   3. The same in the middle of an update over the older build (a\): the older build must be back, every file of it, registered once, and still uninstallable.
#
#   4. An update that FAILS after it has replaced the files (b\test-only\*-FAILTEST.msi), run with the arguments Mesura's updater uses (/qb!): Windows Installer's error box appears, the
#      program on the disk is the new one while it is open, OK is pressed, and every file of the older build must be back. (That the updater records it and starts Mesura again is
#      tools\e2e-update.ps1's rollback scenario.)
#
# 2 to 4 run twice: installed for one user, then for all users (Program Files, HKLM), which is the wizard's default.
#
# The buttons are pressed by window handle (tools\msi-window.inc.ps1), never by coordinates. A cancel that came too late (the install finished first) proves nothing: it is tried again, and
# after three tries it is a FAIL. Mesura's own updater runs msiexec with /qb!, which has no Cancel button, so 3. is the installer opened by hand over an installed copy.
# Sandbox only.
. 'C:\Host\tools\sandbox\inside\common.ps1'
. 'C:\Host\tools\msi-window.inc.ps1'
Say "== installer-cancel $(Get-Date -Format s) on $env:COMPUTERNAME as $env:USERNAME (admin: $(Is-Admin))"
$oldInfo = Get-Content -Raw (Join-Path (Split-Path (Package 'older')) 'build.json') | ConvertFrom-Json
$newInfo = Get-Content -Raw (Join-Path (Split-Path (Package 'newer')) 'build.json') | ConvertFrom-Json
Info 'older build' $oldInfo.version; Info 'newer build' "$($newInfo.version), SHA-256 $((Get-FileHash (Package 'newer') -Algorithm SHA256).Hash)"
Check 'the two builds carry different programs' ($oldInfo.sha256.app -ne $newInfo.sha256.app)
# The scope under test: where it installs, where it registers, and the arguments that choose it.
function Use-Scope([string]$name) {
  $script:scope = $name
  if ($name -eq 'machine') { $script:dir = $pf; $script:regPath = 'HKLM:\Software\Mesura'; $script:props = @('ALLUSERS=1'); $script:tag = ', all users' }
  else { $script:dir = $pu; $script:regPath = 'HKCU:\Software\Mesura'; $script:props = @('ALLUSERS=2', 'MSIINSTALLPERUSER=1'); $script:tag = '' }
}
Use-Scope 'user'
function Reg { try { Get-ItemProperty $script:regPath -ErrorAction Stop } catch { $null } }
# Product code, scope and version of every Mesura Windows Installer knows: a rollback must bring back exactly this.
function Registered { "$(Products | ForEach-Object { "$($_.Code) $($_.Scope) $($_.Version)" })" }
function Tree { $map = [ordered]@{}; foreach ($f in @(Get-ChildItem -LiteralPath $script:dir -Recurse -File -ErrorAction SilentlyContinue | Sort-Object FullName)) { $map[$f.FullName.Substring($script:dir.Length)] = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash }; $map }
function Wait-Idle { $end = (Get-Date).AddMinutes(3); while ((Test-MsiBusy) -and (Get-Date) -lt $end) { Start-Sleep -Milliseconds 300 }; -not (Test-MsiBusy) }
function Describe { (@(Get-MsiDialogs) | ForEach-Object { "[$($_.Class)] '$($_.Title)': $(Get-MsiText $_) {$(@($_.Controls | Where-Object { $_.Class -eq 'Button' } | ForEach-Object { $_.Text }) -join ', ')}" }) -join ' || ' }
# Presses the first of the named buttons found on any of the installer's windows; returns its text.
function Press-Any([string[]]$names) {
  foreach ($d in @(Get-MsiDialogs)) { $b = Get-MsiButton $d $names; if ($b) { [MsiWin]::Press($b.Handle); return ($b.Text -replace '&', '') } }
}

Remove-All

# ---- 1. the wizard ----
$p = Start-Process msiexec -ArgumentList @('/i', "`"$(Package 'newer')`"") -PassThru
$pressed = New-Object System.Collections.Generic.List[string]
$end = (Get-Date).AddMinutes(4); $seen = ''
while (-not $p.HasExited -and (Get-Date) -lt $end) {
  # The wizard's first page is the one with Next and Cancel (the "Preparing to install" box before it has Cancel only and is left alone).
  if (-not $pressed.Contains('Cancel')) {
    $page = @(Get-MsiDialogs | Where-Object { (Get-MsiButton $_ 'Next') -and (Get-MsiButton $_ 'Cancel') }) | Select-Object -First 1
    if ($page) { $seen = Describe; [MsiWin]::Press((Get-MsiButton $page 'Cancel').Handle); $pressed.Add('Cancel') }
  }
  else { $b = Press-Any @('Yes', 'Finish'); if ($b) { $pressed.Add($b) } }
  Start-Sleep -Milliseconds 700
}
Info '[wizard] first page' $seen
$code = if ($p.HasExited) { $p.ExitCode } else { 'still running' }
Check '[wizard] Cancel, Yes and Finish end the wizard with "cancelled by the user" (1602)' ($code -eq 1602 -and $pressed.Contains('Cancel') -and $pressed.Contains('Yes')) "exit $code, pressed: $($pressed -join ', ')$(if ($code -ne 1602) { "; windows: $(Describe)" })"
if (-not $p.HasExited) { try { $p.Kill() } catch { } }
Check '[wizard] nothing was installed: no product, no registration, no program folder, no shortcut' (-not (Products) -and -not (Reg) -and -not (Test-Path $pu) -and -not (Test-Path $pf) -and -not (Test-Path (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Mesura.lnk')))

# ---- 2 and 3. cancelled while the files are being written ----
# $written tells when the program's file has been touched by this install. Returns the exit code and whether Cancel was pressed while the transaction was open and after that moment.
function Cancel-MidInstall([string]$name, [scriptblock]$written) {
  for ($try = 1; $try -le 3; $try++) {
    $log = "C:\Host\out\cancel-$name-$($script:scope)-$try.log"
    $p = Start-Process msiexec -ArgumentList (@('/i', "`"$(Package 'newer')`"") + $script:props + @('/qb', '/norestart', '/l*v', "`"$log`"")) -PassThru
    $during = $false; $pressed = @(); $end = (Get-Date).AddMinutes(5)
    while (-not $p.HasExited -and (Get-Date) -lt $end) {
      if ($during) { $b = Press-Any @('Yes', 'OK'); if ($b) { $pressed += $b } }
      elseif (& $written) { $b = Press-Any @('Cancel'); if ($b) { $during = $true; $pressed += $b } }
      Start-Sleep -Milliseconds 40
    }
    $code = if ($p.HasExited) { $p.ExitCode } else { 'still running' }
    Info "[$name$($script:tag)] try $try" "exit $code; pressed: $($pressed -join ', '); windows now: $(Describe)"
    if ($code -ne 0) { return [pscustomobject]@{ Code = $code; During = $during; Log = $log } }
    # It finished before the cancel took effect: start over from the state before it.
    [void](Wait-Idle); Remove-All
    if ($name -eq 'update') { [void](Install 'older' $script:scope) }
  }
  [pscustomobject]@{ Code = 0; During = $false; Log = $log }
}

foreach ($name in 'user', 'machine') {
  Use-Scope $name
  Remove-All
  $r = Cancel-MidInstall 'first-install' { Test-Path -LiteralPath (Join-Path $dir 'Mesura.exe') }
  Check "[first install$tag] Cancel while the files were being written ends it with 1602" ($r.Code -eq 1602 -and $r.During) "exit $($r.Code)"
  Check "[first install$tag] nothing is left: no program folder, no registration, no product" ((Wait-Idle) -and -not (Test-Path $dir) -and -not (Reg) -and -not (Products))

  Remove-All
  Check "[update$tag] the older build is installed first" ((Install 'older' $scope) -in 0, 3010)
  $before = Tree; $productsBefore = (Registered); $lengthOld = (Get-Item (Join-Path $dir 'Mesura.exe')).LastWriteTimeUtc
  $r = Cancel-MidInstall 'update' { $f = Get-Item -LiteralPath (Join-Path $dir 'Mesura.exe') -ErrorAction SilentlyContinue; -not $f -or $f.LastWriteTimeUtc -ne $lengthOld }
  Check "[update$tag] Cancel after the installer had begun to replace the program ends it with 1602" ($r.Code -eq 1602 -and $r.During) "exit $($r.Code)"
  [void](Wait-Idle)
  $after = Tree
  $diff = @($before.Keys | Where-Object { -not $after.Contains($_) -or $after[$_] -ne $before[$_] }) + @($after.Keys | Where-Object { -not $before.Contains($_) })
  Check "[update$tag] every file of the older build is back, byte for byte, and nothing else" ($before.Count -gt 5 -and $diff.Count -eq 0) "$($before.Count) files; different: $($diff -join ', ')"
  Check "[update$tag] the older build is registered, alone, as the same product as before" ((Reg).Version -eq $oldInfo.version -and (Registered) -eq $productsBefore) "$((Reg).Version)"
  $code = Msi @('/x', "`"$(Package 'older')`"")
  Check "[update$tag] and it still uninstalls: exit 0, nothing left" ($code -eq 0 -and -not (Products) -and -not (Reg) -and -not (Test-Path $dir)) "exit $code"
  Remove-All

  # ---- 4. a failed update, with the updater's own arguments ----
  $fail = @(Get-ChildItem (Join-Path (Split-Path (Package 'newer')) 'test-only') -Filter '*-FAILTEST.msi' -ErrorAction SilentlyContinue) | Select-Object -First 1
  if (-not $fail) { Say "SKIP  [failed update$tag] no FAILTEST package beside the newer build (tools\build-installer.ps1 -FailInstall)" }
  else {
    Check "[failed update$tag] the older build is installed first" ((Install 'older' $scope) -in 0, 3010)
    $before = Tree; $productsBefore = (Registered); $exe = Join-Path $dir 'Mesura.exe'
    $p = Start-Process msiexec -ArgumentList (@('/i', "`"$($fail.FullName)`"") + $props + @("INSTALLFOLDER=`"$dir`"", '/qb!', '/norestart', '/l*v', "C:\Host\out\failed-update-$scope.log")) -PassThru
    $null = $p.Handle
    $box = $null; $hashOpen = ''; $closed = ''; $end = (Get-Date).AddMinutes(5)
    while (-not $p.HasExited -and (Get-Date) -lt $end) {
      $b = Get-MsiErrorBox
      if ($b) {
        if (-not $box) { $box = Get-MsiText $b; $hashOpen = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash }
        $closed = Push-MsiButton $b (Get-MsiButton $b 'OK')
      }
      Start-Sleep -Milliseconds 300
    }
    $code = if ($p.HasExited) { $p.ExitCode } else { "still running; windows: $(Describe)" }
    Check "[failed update$tag] the error box appeared and OK closed it" ([bool]$box -and [bool]$closed) "closed by '$closed': $box"
    Check "[failed update$tag] while it was open the program on the disk was the new build (there was something to roll back)" ($hashOpen -eq $newInfo.sha256.app) $hashOpen
    Check "[failed update$tag] the install ended with 1603" ($code -eq 1603) "exit $code"
    [void](Wait-Idle)
    $after = Tree
    $diff = @($before.Keys | Where-Object { -not $after.Contains($_) -or $after[$_] -ne $before[$_] }) + @($after.Keys | Where-Object { -not $before.Contains($_) })
    Check "[failed update$tag] every file of the older build is back, byte for byte, and nothing else" ($before.Count -gt 5 -and $diff.Count -eq 0) "$($before.Count) files; different: $($diff -join ', ')"
    Check "[failed update$tag] Mesura.exe is the older build again" ((Test-Path $exe) -and (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -eq $oldInfo.sha256.app)
    Check "[failed update$tag] the older build is registered, alone, as the same product as before" ((Reg).Version -eq $oldInfo.version -and (Registered) -eq $productsBefore) "$((Reg).Version)"
    $v = RunCli (Join-Path $dir 'cli\mesura.exe') @('update', 'status')
    Check "[failed update$tag] the restored command line runs and reports the older version, in this scope, as installed" ($v -match "Installed $scope-wide in .*version $([regex]::Escape($oldInfo.version))\.") $v
    $code = Msi @('/x', "`"$(Package 'older')`"")
    Check "[failed update$tag] and it still uninstalls: exit 0, nothing left" ($code -eq 0 -and -not (Products) -and -not (Reg) -and -not (Test-Path $dir)) "exit $code"
    Remove-All
  }
}
Say "== installer-cancel done $(Get-Date -Format s)"
