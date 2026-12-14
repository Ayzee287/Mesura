# Inside Windows Sandbox: the 1.0 release candidate's ONE installer (English and Russian in one MSI) and the update from 0.9.0 to it.
# The packages folder holds a\ (the 0.9.0 release: build.json, Mesura-0.9.0-x64.msi), b\ (the candidate: build.json, Mesura-<v>-x64.msi) and packages.json naming the two MSIs.
#
#   1. The package itself: one MSI whose template lists 1033 and 1049 and which carries the Russian transform.
#   2. English: installed for every user with no language given (this sandbox shows Windows in English): the installer's language value is en, the program is there,
#      the window's accessible names are checked in English (tools\check-ui-names.ps1 on the INSTALLED Mesura.exe), uninstall, reinstall, uninstall.
#   3. Russian: installed with TRANSFORMS=:1049 (what Windows Installer applies by itself when the display language is Russian): the language value is ru; then a
#      local user whose display language is Russian installs it with no language given, to see Windows Installer choose the Russian transform on its own; the window's
#      accessible names are checked in Russian as that user.
#   4. The wizard in both languages: opened, read with UI Automation, screenshot, cancelled (nothing installed by it).
#   5. Update 0.9.0 -> candidate per user: data made by 0.9.0 (a recorded Windows change, preferences, and a NVIDIA profile backup an earlier Mesura kept in a setup's
#      history folder) is byte for byte the same after the update; the candidate lists and reverts the 0.9.0 run; uninstall keeps the data; going back to 0.9.0 is refused.
# Sandbox only. Nothing here runs on the PC you use.
. 'C:\Host\tools\sandbox\inside\common.ps1'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Say "== rc-msi $(Get-Date -Format s) on $env:COMPUTERNAME as $env:USERNAME (admin: $(Is-Admin)); Windows display language $((Get-UICulture).Name)"
Info 'display languages this Windows has' ((Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Control\MUI\UILanguages' -ErrorAction SilentlyContinue | ForEach-Object PSChildName) -join ', ')
$rc = Package 'newer'; $oldMsi = Package 'older'
$rcInfo = Get-Content -Raw (Join-Path (Split-Path $rc) 'build.json') | ConvertFrom-Json
$oldInfo = Get-Content -Raw (Join-Path (Split-Path $oldMsi) 'build.json') | ConvertFrom-Json
Info 'candidate' "$($rcInfo.version), $([IO.Path]::GetFileName($rc)), SHA-256 $((Get-FileHash $rc -Algorithm SHA256).Hash)"
Info 'older release' "$($oldInfo.version), $([IO.Path]::GetFileName($oldMsi))"
Check 'exactly one MSI in the candidate folder' (@(Get-ChildItem (Split-Path $rc) -Filter '*.msi').Count -eq 1)
Remove-All
$machineKey = 'HKLM:\Software\Mesura'
# tools\check-ui-names.ps1 reads the app's strings from src\Mesura.App\Localization beside its tools folder: both are copied here from the packages folder (uinames\).
$uiNames = 'C:\uinames\tools\check-ui-names.ps1'
New-Item -ItemType Directory -Force 'C:\uinames\tools', 'C:\uinames\src\Mesura.App\Localization' | Out-Null
Copy-Item 'C:\Host\tools\check-ui-names.ps1' 'C:\uinames\tools\'
Copy-Item 'C:\Host\packages\uinames\*.json' 'C:\uinames\src\Mesura.App\Localization\'
function Language { (Get-ItemProperty $machineKey -ErrorAction SilentlyContinue).Language }
function Shot([string]$name) {
  try { $b = [System.Windows.Forms.SystemInformation]::VirtualScreen; $bmp = New-Object System.Drawing.Bitmap($b.Width, $b.Height); [System.Drawing.Graphics]::FromImage($bmp).CopyFromScreen($b.X, $b.Y, 0, 0, $bmp.Size); $bmp.Save("C:\Host\out\$name.png") } catch { Info "no screenshot $name" $_.Exception.Message }
}

# ---- 1. the package ----
$wi = New-Object -ComObject WindowsInstaller.Installer
$db = $wi.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $wi, [object[]]@([string]$rc, [int]0))   # plain values: a PowerShell-wrapped path is a type mismatch to COM
$si = $db.GetType().InvokeMember('SummaryInformation', 'GetProperty', $null, $db, @(0))
$template = $si.GetType().InvokeMember('Property', 'GetProperty', $null, $si, @(7))
$view = $db.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $db, @('SELECT `Name` FROM `_Storages`')); [void]$view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
$storages = @(); while ($r = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)) { $storages += $r.GetType().InvokeMember('StringData', 'GetProperty', $null, $r, @(1)) }
[void]$view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null)
[void][Runtime.InteropServices.Marshal]::ReleaseComObject($db)
Check '[package] one MSI for both languages: template x64;1033,1049 and the Russian transform inside' ($template -eq 'x64;1033,1049' -and $storages -contains '1049') "template '$template', sub-storages $($storages -join ',')"

# ---- 2. English ----
$log = 'C:\Host\out\msi-en.log'
$code = Msi @('/i', "`"$rc`"", 'ALLUSERS=1', '/l*v', "`"$log`"")
Check '[en] installs for every user with no language given' ($code -eq 0 -and (Test-Path (Join-Path $pf 'Mesura.exe')) -and (Test-Path (Join-Path $pf 'cli\mesura.exe'))) "exit $code"
Check '[en] the installer chose English (language value en)' ((Language) -eq 'en') "Language=$(Language)"
$version = (Get-ItemProperty $machineKey -ErrorAction SilentlyContinue).Version
Check '[en] the installed version is the candidate' ($version -eq $rcInfo.version) "Version=$version"
$names = (& powershell -NoProfile -ExecutionPolicy Bypass -File $uiNames -Exe (Join-Path $pf 'Mesura.exe') -Lang en 2>&1 | Out-String)
Get-Process Mesura -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Info '[en] check-ui-names' (($names.Trim() -split "`n" | Select-Object -Last 4) -join ' / ')
Check '[en] every control of the installed window has an English accessible name' ($names -match 'OK: every control on every page has an accessible name \(en\)')
$cliText = RunCli (Join-Path $pf 'cli\mesura.exe') @('gpu', 'graphics', '--json')
Check '[en] mesura gpu graphics --json answers (read only)' ($cliText.Length -gt 2) "$($cliText.Length) characters"
$code = Msi @('/x', "`"$rc`"")
Check '[en] uninstalls: program and registration gone' ($code -eq 0 -and -not (Test-Path (Join-Path $pf 'Mesura.exe')) -and -not (Products)) "exit $code"
$code = Msi @('/i', "`"$rc`"", 'ALLUSERS=1')
Check '[en] installs again after the uninstall' ($code -eq 0 -and (Test-Path (Join-Path $pf 'Mesura.exe')) -and @(Products).Count -eq 1) "exit $code"
$code = Msi @('/x', "`"$rc`"")
Check '[en] and uninstalls again' ($code -eq 0 -and -not (Products)) "exit $code"

# ---- 3. Russian ----
$code = Msi @('/i', "`"$rc`"", 'ALLUSERS=1', 'TRANSFORMS=:1049', '/l*v', '"C:\Host\out\msi-ru-forced.log"')
Check '[ru] installs with the Russian transform (TRANSFORMS=:1049)' ($code -eq 0 -and (Test-Path (Join-Path $pf 'Mesura.exe'))) "exit $code"
Check '[ru] the language value is ru' ((Language) -eq 'ru') "Language=$(Language)"
$code = Msi @('/x', "`"$rc`"")
Check '[ru] uninstalls' ($code -eq 0 -and -not (Products)) "exit $code"

# A user whose Windows is in Russian: the Default profile is given Russian as display language (this sandbox only), a local administrator is made from it, and that user
# installs the package with no language given. Random password, never written anywhere; the user is removed afterwards.
$ruPassword = 'Ru!' + ([guid]::NewGuid().ToString('N')).Substring(0, 10)
$old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
reg load 'HKU\MesuraDefault' 'C:\Users\Default\NTUSER.DAT' | Out-Null
reg add 'HKU\MesuraDefault\Control Panel\Desktop' /v PreferredUILanguages /t REG_MULTI_SZ /d 'ru-RU' /f | Out-Null
reg add 'HKU\MesuraDefault\Control Panel\International' /v LocaleName /t REG_SZ /d 'ru-RU' /f | Out-Null
[GC]::Collect(); reg unload 'HKU\MesuraDefault' | Out-Null
net user mesuraru $ruPassword /add | Out-Null; net localgroup Administrators mesuraru /add | Out-Null
$ErrorActionPreference = $old
$cred = New-Object System.Management.Automation.PSCredential('mesuraru', (ConvertTo-SecureString $ruPassword -AsPlainText -Force))
$probe = 'C:\Host\out\ru-user-culture.txt'
try {
  Start-Process powershell -Credential $cred -LoadUserProfile -Wait -WindowStyle Hidden -ArgumentList @('-NoProfile', '-Command', "[Globalization.CultureInfo]::CurrentUICulture.Name | Set-Content '$probe'")
  $ruCulture = (Get-Content $probe -ErrorAction SilentlyContinue | Select-Object -First 1)
  Info '[ru] the Russian user''s display language' "$ruCulture"
  $p = Start-Process msiexec -Credential $cred -LoadUserProfile -PassThru -ArgumentList @('/i', "`"$rc`"", 'ALLUSERS=1', '/qn', '/norestart', '/l*v', '"C:\Host\out\msi-ru-auto.log"')
  [void]$p.WaitForExit(300000)
  # A process started with -Credential gives no exit code here: the result is read from the installation itself and from Windows Installer's log.
  $autoLog = [IO.File]::ReadAllText('C:\Host\out\msi-ru-auto.log', [Text.Encoding]::Unicode)
  $chose = $autoLog -match 'Looking for storage transform: 1049' -and $autoLog -match 'Property\(S\): ProductLanguage = 1049'
  Info '[ru] Windows Installer''s language properties for that user' ((([regex]::Matches($autoLog, 'Property\(S\): (UserLanguageID|SystemLanguageID|ProductLanguage) = \d+') | ForEach-Object Value) | Select-Object -Unique) -join '; ')
  Check '[ru] a user whose Windows is Russian installs with no language given, and Windows Installer chooses Russian by itself' ($chose -and (Language) -eq 'ru' -and (Test-Path (Join-Path $pf 'Mesura.exe'))) "Language=$(Language), user's display language (.NET) $ruCulture"
  $ruNames = 'C:\Host\out\check-ui-names-ru.txt'
  Start-Process powershell -Credential $cred -LoadUserProfile -Wait -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', "& '$uiNames' -Exe '$(Join-Path $pf 'Mesura.exe')' -Lang ru *>&1 | Out-File -Encoding utf8 '$ruNames'")
  Get-Process Mesura -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
  $ruText = Get-Content -Raw $ruNames -ErrorAction SilentlyContinue
  Info '[ru] check-ui-names as the Russian user' ((("$ruText").Trim() -split "`n" | Select-Object -Last 4) -join ' / ')
  Check '[ru] every control of the installed window has a Russian accessible name' ("$ruText" -match 'OK: every control on every page has an accessible name \(ru\)')
} catch { Check '[ru] the Russian user could run the installer' $false $_.Exception.Message }
Remove-All
$old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; net user mesuraru /delete | Out-Null; $ErrorActionPreference = $old

# ---- 4. the wizard in both languages (read, screenshot, cancelled) ----
function Wizard-Texts {
  $ids = @(Get-Process msiexec -ErrorAction SilentlyContinue | ForEach-Object Id)
  foreach ($w in [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
    if ($ids -contains $w.Current.ProcessId -and $w.Current.Name -and $w.Current.Name -ne 'Windows Installer') {
      @($w.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name } | ForEach-Object { $_.Current.Name }) -join ' | '
    }
  }
}
foreach ($case in @(@{ Name = 'wizard-en'; Args = @() ; Title = 'Mesura Setup'; Button = 'Next' }, @{ Name = 'wizard-ru'; Args = @('TRANSFORMS=:1049'); Title = 'Установка Mesura'; Button = 'Далее' })) {
  $proc = Start-Process msiexec -ArgumentList (@('/i', "`"$rc`"") + $case.Args) -PassThru
  # The wizard's window title is its language's ("Mesura Setup" / "Установка Mesura"); the page is read with UI Automation and a screenshot is kept.
  # Windows Installer first shows its own 'Preparing to install...' box titled 'Windows Installer'; Wizard-Texts skips it, so wait until the package's wizard can be read.
  $text = ''
  for ($i = 0; $i -lt 120 -and -not $text; $i++) { Start-Sleep 1; $text = try { (Wizard-Texts) -join ' || ' } catch { '' } }
  Start-Sleep 3; Shot $case.Name
  $text = try { (Wizard-Texts) -join ' || ' } catch { '' }
  Info "[$($case.Name)] first page" $text
  # The wizard's window belongs to a msiexec process whose MainWindowTitle .NET often reads as empty, so its title and buttons are taken from UI Automation.
  $parts = @($text -split ' \| ' | ForEach-Object { $_.Trim() })
  Check "[$($case.Name)] the wizard's window is in its language" (($parts -contains $case.Title) -and ($parts -contains $case.Button)) "expected title '$($case.Title)' and button '$($case.Button)'; screenshot $($case.Name).png"
  Get-Process msiexec -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -ne 0 -and $_.MainWindowHandle -ne 0 } | Stop-Process -Force -ErrorAction SilentlyContinue
  try { if (-not $proc.HasExited) { $proc.Kill() } } catch { }
  Start-Sleep 3
}
Check '[wizard] nothing was installed by the cancelled wizards' (-not (Products))

# ---- 5. update 0.9.0 -> candidate, per user ----
function Reg { try { Get-ItemProperty 'HKCU:\Software\Mesura' -ErrorAction Stop } catch { $null } }
function Hashes([string]$root) { $map = [ordered]@{}; foreach ($f in @(Get-ChildItem -LiteralPath $root -Recurse -File -ErrorAction SilentlyContinue | Sort-Object FullName)) { $map[$f.FullName.Substring($root.Length)] = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash }; $map }
$user = @('ALLUSERS=2', 'MSIINSTALLPERUSER=1')
$audio = 'HKCU:\Software\Microsoft\Multimedia\Audio'
function Ducking { (Get-ItemProperty -LiteralPath $audio -ErrorAction SilentlyContinue).UserDuckingPreference }
$code = Msi (@('/i', "`"$oldMsi`"") + $user)
$cli = Join-Path $pu 'cli\mesura.exe'
Check '[0.9.0] the 0.9.0 release installs per user' ($code -eq 0 -and (Reg).Version -eq $oldInfo.version -and (Test-Path $cli)) "exit $code, $((Reg).Version)"
if (Test-Path $cli) {
  if (-not (Test-Path $audio)) { New-Item -Path $audio -Force | Out-Null }
  Set-ItemProperty -LiteralPath $audio -Name UserDuckingPreference -Value 1 -Type DWord
  $apply = RunCli $cli @('windows', 'apply', '--id', 'audio.no-ducking', '--apply')
  $run = if ($apply -match 'history run ([0-9A-Za-z-]+)') { $Matches[1] } else { $null }
  Check '[0.9.0] the 0.9.0 command line applies a per-user change and records a run (Activity and Undo)' ([bool]$run -and (Ducking) -eq 3) "run $run, value $(Ducking)"
  $settings = Join-Path $data 'Setup\app-settings.json'
  New-Item -ItemType Directory -Force (Split-Path $settings) | Out-Null
  [IO.File]::WriteAllText($settings, '{ "UpdateChannel": "stable", "CheckForUpdates": false }', (New-Object Text.UTF8Encoding($false)))
  # A NVIDIA profile backup as an earlier Mesura kept it: only in a setup's history folder, with no integrity record where only administrators can change it.
  $legacy = Join-Path $data 'Setup\history\20261101T120000Z-setup\files\nvidia-profiles-before.nip'
  New-Item -ItemType Directory -Force (Split-Path $legacy) | Out-Null
  [IO.File]::WriteAllText($legacy, '<?xml version="1.0" encoding="utf-16"?><ArrayOfProfile><Profile><ProfileName>Some Game</ProfileName><Executeables><string>game.exe</string></Executeables><Settings /></Profile></ArrayOfProfile>', [Text.Encoding]::Unicode)
  $before = Hashes $data
  Info 'user data before the update' "$($before.Count) files"
  $code = Msi (@('/i', "`"$rc`"") + $user)
  Check '[update] the candidate installs over 0.9.0' ($code -eq 0 -and (Reg).Version -eq $rcInfo.version) "exit $code, $((Reg).Version)"
  Check '[update] exactly one Mesura product is registered' (@(Products).Count -eq 1) "$(@(Products) | ForEach-Object { $_.Version })"
  Check '[update] the installed program is the candidate (hash equals the build record)' ((Get-FileHash (Join-Path $pu 'Mesura.exe') -Algorithm SHA256).Hash -eq $rcInfo.sha256.app -and (Get-FileHash $cli -Algorithm SHA256).Hash -eq $rcInfo.sha256.cli)
  $after = Hashes $data
  $changed = @($before.Keys | Where-Object { -not $after.Contains($_) -or $after[$_] -ne $before[$_] })
  Check '[data] every file 0.9.0 left, the old NVIDIA backup included, is byte for byte the same after the update' ($changed.Count -eq 0) "changed or missing: $($changed -join ', ')"
  Check '[data] the candidate did not move the old NVIDIA backup into the protected store' (-not (Test-Path (Join-Path $env:ProgramData 'MesuraTools\nvidia-backups\20261101T120000Z-setup')))
  $list = RunCli $cli @('history', 'list')
  Check '[data] the candidate lists the run 0.9.0 recorded (Activity)' ($run -and $list -like "*$run*")
  [void](RunCli $cli @('windows', 'revert', '--run', $run, '--apply'))
  Check '[data] the candidate undoes the 0.9.0 run: the value is back (read from the registry)' ((Ducking) -eq 1) "value $(Ducking)"
  $code = Msi @('/x', "`"$rc`"")
  $afterRemove = Hashes $data
  $lost = @($before.Keys | Where-Object { $_ -notlike '*\Setup\history*' -and -not $afterRemove.Contains($_) })
  Check '[uninstall] uninstalling the candidate keeps the data, the old NVIDIA backup included' ($code -eq 0 -and -not (Reg) -and $lost.Count -eq 0 -and (Test-Path $legacy)) "exit $code, lost: $($lost -join ', ')"
  [void](Msi (@('/i', "`"$rc`"") + $user))
  $code = Msi (@('/i', "`"$oldMsi`"") + $user)
  Check '[downgrade] installing 0.9.0 over the candidate is refused and leaves the candidate' ($code -ne 0 -and (Reg).Version -eq $rcInfo.version) "exit $code, $((Reg).Version)"
}
Remove-All
Remove-ItemProperty -LiteralPath $audio -Name UserDuckingPreference -ErrorAction SilentlyContinue
Say "== rc-msi done $(Get-Date -Format s)"
