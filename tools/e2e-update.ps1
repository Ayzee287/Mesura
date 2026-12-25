# End-to-end check of installing and updating, without publishing anything (docs/testing-0.3.md). It installs an OLD build for the current user into a
# throwaway folder (spaces and Cyrillic in the path), starts it against a local update server and the NEW build, drives the window with UI Automation
# (View update, Install and restart, confirm), lets the updater and the Windows Installer run, and reads the result back independently: the registry, the
# files' hashes, the update result file, the running process. Failure scenarios do the same with a tampered manifest, a corrupted download, no network and
# an installer that fails (the previous version must come back).
#
#   powershell -ExecutionPolicy Bypass -File tools\e2e-update.ps1 -Old <folder of the old build> -New <folder of the new build> [-Scenario happy,tampered,corrupt,offline,rollback]
#
# Needs: both build folders from tools\publish.ps1 + tools\build-installer.ps1 (the new one also tools\make-release.ps1's key), a signing key, and, for
# `rollback`, a Mesura-<v>-x64-FAILTEST.msi in the new folder (tools\build-installer.ps1 -FailInstall). It uses an isolated data folder (MESURA_DATA_DIR) and the
# throwaway install folder; it backs up and restores your Start menu Mesura shortcut (the installer takes it over, as it should in real use), and uninstalls
# what it installed. It never touches %LOCALAPPDATA%\Programs\Mesura, per-machine locations or your real settings. No UAC prompt appears (per-user installs).
param(
  [Parameter(Mandatory = $true)][string]$Old,
  [Parameter(Mandatory = $true)][string]$New,
  [string[]]$Scenario = @('happy', 'tampered', 'corrupt', 'offline', 'rollback'),   # also: resume (the server cuts the download once), killed (the installer is killed midway)
  [string]$Work = '',
  [string]$Report = '',
  # Use the real update source (GitHub releases, the Preview channel) instead of the local test server. Only the happy path runs, and only after the owner has
  # published a Preview release of the build in -New (an external step: docs/updates.md); tools\verify-published.ps1 checks that publication first.
  [switch]$RealSource,
  # Run as ANOTHER Windows user (a throwaway local account) so a real installation of Mesura on this PC is never involved: that account has no access to the signing key, so
  # the signed update folders are made beforehand by the key holder with tools\e2e-update-stage.ps1 and handed over here (folders ok, tamper, fail).
  [string]$Staged = '',
  # Machine-wide install (Program Files, HKLM): the update then goes through the elevated stage and updater (docs/security.md). Run as a throwaway local ADMINISTRATOR
  # (docs/testing-lifecycle.md): elevation then needs no password, and the first user's per-user installation is still never seen. The window itself stays unelevated.
  [switch]$AllUsers,
  # Tests this test (rollback scenario only): breaks one thing on purpose, so the run MUST end with a failed VERDICT. no-failure serves a package that installs; changed-file alters a file after
  # the rollback; ghost-registration adds a second "Mesura" to the list of installed programs. tools\sandbox\inside\update-flow-allusers.ps1 runs all three.
  [ValidateSet('', 'no-failure', 'changed-file', 'ghost-registration')][string]$Sabotage = '',
  # Writes everything the script says to this file as well (a run as another user has no console to read afterwards).
  [string]$Transcript = ''
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
if ($Transcript) { Start-Transcript -Path $Transcript | Out-Null }
$Scenario = @($Scenario | ForEach-Object { $_ -split ',' })   # -File passes 'a,b' as one string
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
. (Join-Path $PSScriptRoot 'msi-window.inc.ps1')
$A = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]
$Old = (Resolve-Path $Old).Path; $New = (Resolve-Path $New).Path
$oldInfo = Get-Content -Raw (Join-Path $Old 'build.json') | ConvertFrom-Json; $newInfo = Get-Content -Raw (Join-Path $New 'build.json') | ConvertFrom-Json
$oldMsi = Join-Path $Old "Mesura-$($oldInfo.version)-x64.msi"; $newMsi = Join-Path $New "Mesura-$($newInfo.version)-x64.msi"
$failMsi = Join-Path $New "test-only\Mesura-$($newInfo.version)-x64-FAILTEST.msi"
if (-not (Test-Path $failMsi)) { $failMsi = Join-Path $New "Mesura-$($newInfo.version)-x64-FAILTEST.msi" }   # builds before rc2 kept it beside the installers
# D-105: the TEST key (the builds under test are made with -TestUpdateKey); never the production key.
$key = Join-Path $env:USERPROFILE '.mesura-test-signing\update-signing-test.pk8'
if ($Staged) { $Staged = (Resolve-Path $Staged).Path }
if (-not $Work) { $Work = Join-Path ([IO.Path]::GetTempPath()) ('mesura-e2e-' + [Guid]::NewGuid().ToString('N').Substring(0, 6)) }
$cyrillic = 'Программы'   # Cyrillic on purpose; this file is saved with a BOM so Windows PowerShell 5.1 reads it as UTF-8
$install = if ($AllUsers) { Join-Path $env:ProgramFiles "$cyrillic Mesura E2E" } else { Join-Path $Work "$cyrillic Mesura" }    # spaces and Cyrillic on purpose
$regKey = if ($AllUsers) { 'HKLM:\Software\Mesura' } else { 'HKCU:\Software\Mesura' }
$productsKey = if ($AllUsers) { 'HKLM:\SOFTWARE\Classes\Installer\Products' } else { 'HKCU:\Software\Microsoft\Installer\Products' }
$elev = @{}; if ($AllUsers) { $elev.Verb = 'RunAs' }
$scopeArgs = if ($AllUsers) { 'ALLUSERS=1' } else { '' }
$payloadExe = Join-Path (Join-Path $New 'Mesura') 'Mesura.exe'
$data = Join-Path $Work 'data'; $serve = Join-Path $Work 'server'
# Every "byte for byte" check below tells the old program from the new one by its bytes: with two builds of the same bytes they would pass or fail on nothing (S0-06).
if ((Get-FileHash -LiteralPath $payloadExe -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath (Join-Path $Old 'Mesura\Mesura.exe') -Algorithm SHA256).Hash) { throw "The old and the new build carry the same Mesura.exe: this check can't tell one from the other. Use two different builds (tools\sandbox\make-test-packages.ps1 makes them)." }
$selfElevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)   # an elevated script can read an elevated window
$lnk = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Mesura.lnk'
$results = New-Object System.Collections.Generic.List[string]; $failed = $false; $startedAt = Get-Date
function Check([string]$what, [bool]$ok, [string]$detail = '') { $what = $what.Replace('[happy]', "[$script:scenarioName]"); $script:failed = $script:failed -or -not $ok; $line = "{0,-5} {1} {2}" -f $(if ($ok) { 'PASS' } else { 'FAIL' }), $what, $detail; $results.Add($line); Write-Host $line -ForegroundColor $(if ($ok) { 'Green' } else { 'Red' }) }
# Every place Windows keeps an installed program, for this user and for the whole PC: one Mesura is one entry in the programs list and one product, in the scope it was installed for.
function Registrations {
  $hits = @()
  foreach ($k in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall') {
    foreach ($e in @(Get-ChildItem $k -ErrorAction SilentlyContinue)) { $p = Get-ItemProperty $e.PSPath -ErrorAction SilentlyContinue; if ($p.DisplayName -eq 'Mesura') { $hits += "program $($p.DisplayVersion) $($e.PSChildName)" } }
  }
  foreach ($k in 'HKLM:\SOFTWARE\Classes\Installer\Products', 'HKCU:\Software\Microsoft\Installer\Products') {
    foreach ($e in @(Get-ChildItem $k -ErrorAction SilentlyContinue)) { if ((Get-ItemProperty $e.PSPath -ErrorAction SilentlyContinue).ProductName -eq 'Mesura') { $hits += "product $(if ($k -like 'HKLM*') { 'all users' } else { 'this user' }) $($e.PSChildName)" } }
  }
  $hits
}
# What Windows Installer itself answers about a product (not the registry): its state (5 = installed), version and whether it is for all users (1) or for this user (0).
function Installer-State([string]$code) {
  if (-not $code) { return 'no product' }
  try {
    $wi = New-Object -ComObject WindowsInstaller.Installer; $get = [Reflection.BindingFlags]::GetProperty
    $state = $wi.GetType().InvokeMember('ProductState', $get, $null, $wi, @("{$code}"))
    $info = foreach ($n in 'VersionString', 'AssignmentType') { $wi.GetType().InvokeMember('ProductInfo', $get, $null, $wi, @("{$code}", $n)) }
    "state $state, version $($info[0]), $(if ($info[1] -eq '1') { 'all users' } else { 'this user' })"
  } catch { "not readable: $($_.Exception.InnerException.Message)" }
}
# The restored (or updated) copy's own command line, asked which Mesura is installed: that it runs at all, and that it names the right version and scope.
function Ask-Cli { $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; try { (& (Join-Path $install 'cli\mesura.exe') update status 2>&1 | Out-String).Trim() } catch { "did not run: $_" } finally { $ErrorActionPreference = $old } }
# The desktop itself (explorer.exe): a Mesura started again after an update must run as the same user, at the same level.
function Desktop-Level { $x = Get-Process explorer -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq (Get-Process -Id $PID).SessionId } | Select-Object -First 1; if ($x) { [Tok]::Elevated($x.Id) } else { $null } }
function Owner-Of([int]$procId) { $o = Get-CimInstance Win32_Process -Filter "ProcessId=$procId" -ErrorAction SilentlyContinue | Invoke-CimMethod -MethodName GetOwner -ErrorAction SilentlyContinue; "$($o.Domain)\$($o.User)" }
function Check-Restarted($process, [int]$level) {
  $desktop = Desktop-Level; $owner = Owner-Of ([int]$process.ProcessId)
  Check "[$script:scenarioName] the restarted Mesura runs as the signed-in user, at the desktop's own level" ($null -ne $desktop -and $level -eq $desktop -and $owner -eq "$env:USERDOMAIN\$env:USERNAME") "$owner, level $level, desktop $desktop$(if ($desktop -eq 1) { ' (every program is elevated here, User Account Control is off: dropping the administrator rights is not shown by this run)' })"
}
function Msi([string]$verb, [string]$pkg, [string]$extra = '') { $p = Start-Process msiexec -ArgumentList "/$verb `"$pkg`" /qn $extra /l*v `"$Work\msi-$verb.log`"" -Wait -PassThru @elev; $p.ExitCode }
function Reg-Version { try { (Get-ItemProperty $script:regKey -ErrorAction Stop).Version } catch { $null } }
# The Windows Installer products named Mesura that this user has registered (their product codes), read from the registry.
function Mesura-Products {
  $list = @()
  foreach ($k in Get-ChildItem $script:productsKey -ErrorAction SilentlyContinue) {
    if ((Get-ItemProperty $k.PSPath -ErrorAction SilentlyContinue).ProductName -eq 'Mesura') {
      $c = $k.PSChildName; $r = { param($x) -join $x[($x.Length - 1)..0] }
      $pairs = ($c.Substring(16) -split '(..)' | Where-Object { $_ }) | ForEach-Object { -join $_[1..0] }
      $list += "{0}-{1}-{2}-{3}-{4}" -f (& $r $c.Substring(0, 8)), (& $r $c.Substring(8, 4)), (& $r $c.Substring(12, 4)), ($pairs[0] + $pairs[1]), ($pairs[2..7] -join '')
    }
  }
  $list
}
Add-Type -TypeDefinition @"
using System; using System.Runtime.InteropServices;
public static class Tok {
  [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint a, bool i, int pid);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr p, uint a, out IntPtr t);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr t, int c, out int info, int len, out int ret);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  // 1 elevated, 0 not elevated, -1 the token could not be opened (a process of higher integrity than the caller's: elevated)
  public static int Elevated(int pid) {
    IntPtr p = OpenProcess(0x1000, false, pid); if (p == IntPtr.Zero) return -1;
    try { IntPtr t; if (!OpenProcessToken(p, 8, out t)) return -1; try { int e, r; return GetTokenInformation(t, 20, out e, 4, out r) ? e : -1; } finally { CloseHandle(t); } } finally { CloseHandle(p); }
  }
}
"@
# Mesura processes that run from the install folder under test (never anyone else's Mesura), by the process table so elevated ones are listed too.
function Test-Mesura {
  # An elevated process shows no path to this (unelevated) script: it is counted when it started after this script did and is the only kind left (the machine-wide install).
  @(Get-CimInstance Win32_Process -Filter "Name='Mesura.exe'" -ErrorAction SilentlyContinue | Where-Object {
      ($_.ExecutablePath -and $_.ExecutablePath.StartsWith($install, [StringComparison]::OrdinalIgnoreCase)) -or ($AllUsers -and -not $_.ExecutablePath -and $_.CreationDate -gt $script:startedAt)
    })
}
# Runs a script block in an elevated PowerShell and waits (the update's installer, started by the elevated updater, owns windows and processes this script cannot touch).
function Invoke-Elevated([string]$code) {
  $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code))
  Start-Process powershell -ArgumentList '-NoProfile', '-NonInteractive', '-EncodedCommand', $encoded -Verb RunAs -Wait -WindowStyle Hidden
}
function Kill-Pid([int]$procId) { try { Stop-Process -Id $procId -Force -ErrorAction Stop } catch { if ($AllUsers) { Start-Process taskkill -ArgumentList "/F /T /PID $procId" -Verb RunAs -Wait -WindowStyle Hidden } } }
function Kill-Mesura { foreach ($m in Test-Mesura) { Kill-Pid $m.ProcessId }; Start-Sleep -Milliseconds 500 }
function Remove-Install { if (Test-Path $install) { if ($AllUsers) { Start-Process cmd -ArgumentList "/c rmdir /s /q `"$install`"" -Verb RunAs -Wait -WindowStyle Hidden } else { Remove-Item -Recurse -Force $install -ErrorAction SilentlyContinue } } }
function Hash([string]$f) { if (Test-Path -LiteralPath $f) { (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash } else { '' } }
# Its own variables have names no caller uses: the block runs inside this function's scope, so a plain $r here would hide a caller's $r from the second try on.
function Wait-For([scriptblock]$cond, [int]$seconds = 30) { $waitForEnd = (Get-Date).AddSeconds($seconds); while ((Get-Date) -lt $waitForEnd) { $waitForGot = & $cond; if ($waitForGot) { return $waitForGot }; Start-Sleep -Milliseconds 500 }; return $null }
function Prepare-Server([string]$msiToServe, [switch]$Tamper) {
  if (Test-Path $serve) { Remove-Item -Recurse -Force $serve }
  New-Item -ItemType Directory -Force $serve | Out-Null
  if ($Staged) {
    $kind = if ($Tamper) { 'tamper' } elseif ($msiToServe -eq $failMsi) { 'fail' } else { 'ok' }
    Copy-Item (Join-Path $Staged "$kind\*") $serve -Recurse -Force
    return
  }
  Copy-Item $msiToServe (Join-Path $serve "Mesura-$($newInfo.version)-x64.msi")
  Set-Content (Join-Path $Work 'notes-en.txt') "- End-to-end test notes.`n- Second line." -Encoding UTF8
  Copy-Item (Join-Path $New 'build.json') (Join-Path $serve 'build.json')
  dotnet run --project (Join-Path $repo 'tools\Mesura.ReleaseTool') -c Release -- manifest --channel preview --version $newInfo.version --msi (Join-Path $serve "Mesura-$($newInfo.version)-x64.msi") --url "http://127.0.0.1:8097/Mesura-$($newInfo.version)-x64.msi" --notes-en (Join-Path $Work 'notes-en.txt') --key $key --out $serve | Out-Null
  if ($LASTEXITCODE -ne 0) { throw 'signing the test manifest failed' }
  if ($Tamper) { $m = Join-Path $serve 'update-preview.json'; (Get-Content -Raw $m).Replace($newInfo.version, '9.9.9') | Set-Content $m -NoNewline }
}
function Start-Server([string]$mode = 'ok') {
  $script:serverLog = Join-Path $Work ("server-" + [Guid]::NewGuid().ToString('N').Substring(0, 6) + ".log")
  Start-Process powershell -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$repo\tools\update-test-server.ps1`" -Dir `"$serve`" -Port 8097 -Mode $mode" -WindowStyle Hidden -RedirectStandardOutput $script:serverLog | Out-Null
  Start-Sleep 2
}
function Stop-Server { Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -match 'update-test-server' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue } }
# An elevated updater starts Mesura again as the desktop's user, with that user's own environment (ShellProcess): variables set only in this process are gone by then, and the restarted
# Mesura would look at the default data folder and the real update server (seen in the Sandbox, 2026-12-19: it never found the result it should report). There they are set for the user too,
# and put back at the end.
$persistEnvironment = $selfElevated -or $AllUsers; $environmentBefore = @{}
function Set-TestEnvironment([string]$name, [string]$value) {
  Set-Item "Env:$name" $value
  if (-not $persistEnvironment) { return }
  if (-not $environmentBefore.ContainsKey($name)) { $environmentBefore[$name] = [Environment]::GetEnvironmentVariable($name, 'User') }
  [Environment]::SetEnvironmentVariable($name, $value, 'User')
}
function Restore-TestEnvironment { foreach ($n in @($environmentBefore.Keys)) { [Environment]::SetEnvironmentVariable($n, $environmentBefore[$n], 'User') } }
function Start-App([bool]$online = $true, [switch]$KeepData) {
  if (-not $KeepData) {
    if (Test-Path $data) { Remove-Item -Recurse -Force $data }
    New-Item -ItemType Directory -Force (Join-Path $data 'Setup') | Out-Null
    '{ "Language": "en", "UpdateChannel": "preview" }' | Set-Content (Join-Path $data 'Setup\app-settings.json')   # the window's language is fixed, so the controls can be found by name
  }
  Set-TestEnvironment 'MESURA_DATA_DIR' $data
  if ($RealSource) { Remove-Item Env:MESURA_UPDATE_BASE -ErrorAction SilentlyContinue } else { Set-TestEnvironment 'MESURA_UPDATE_BASE' $(if ($online) { 'http://127.0.0.1:8097' } else { 'http://127.0.0.1:8098' }) }
  $p = Start-Process (Join-Path $install 'Mesura.exe') -ArgumentList '--no-elevate' -PassThru
  $d = (Get-Date).AddSeconds(40); while ($p.MainWindowHandle -eq 0 -and (Get-Date) -lt $d) { Start-Sleep -Milliseconds 300; $p.Refresh() }
  $p
}
# Mesura started again by the user (no argument from the updater, the same data): its window's root element, once its texts can be read.
function Start-Again { Window-Of (Start-App -KeepData) }
# The window's root element, once its texts can be read. Seen in the Sandbox (Validation Gate 1, and 2026-12-19: 45 s of empty readings): the element taken from the window's handle at start can
# list nothing for good while the window is drawn in full; the same window taken from the desktop's list is read then. When neither can be read, the empty one is returned and the checks fail on it.
function Window-Of($process, [int]$seconds = 30) {
  $byHandle = $A::FromHandle($process.MainWindowHandle); $ofProcess = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $process.Id)
  $read = Wait-For { foreach ($e in @($byHandle) + @($A::RootElement.FindAll($TS::Children, $ofProcess))) { if (Texts $e) { return $e } } } $seconds
  if ($read) { $read } else { Save-Screen 'window-not-readable'; $byHandle }
}
function Save-Screen([string]$name) {
  try {
    Add-Type -AssemblyName System.Drawing, System.Windows.Forms
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    [System.Drawing.Graphics]::FromImage($bmp).CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size); $bmp.Save((Join-Path (Split-Path $Report) "$name.png"))
  } catch { }
}
# The user's choices in Mesura's settings file. The time of the last check for updates is left out: Mesura writes it at every start.
function Settings-Kept { $j = Get-Content -Raw -Encoding UTF8 (Join-Path $data 'Setup\app-settings.json') -ErrorAction SilentlyContinue | ConvertFrom-Json; if ($j) { $j | Select-Object * -ExcludeProperty LastUpdateCheckUtc | ConvertTo-Json -Compress -Depth 6 } else { 'unreadable' } }
# What a scenario must have shown, every item of it (2026-12-19): a PASS line for each, and no FAIL or SKIP line at all. Counting PASS lines is not enough: a check that never ran (the app
# did not come back, a window could not be read) leaves no line, and the rest would look like a success.
$mandatory = @{
  rollback = @(
    'the installer failed in front of the user', 'the failing install HAD replaced the program', 'the failed install is recorded as failed and rolled back', 'the Windows Installer transaction is over',
    'the previous version is back: registry', 'the previous Mesura.exe is back byte for byte', 'every file of the install folder is what it was', 'the product registered with Windows Installer is the one from before',
    'Mesura was started again from the installed folder, told that the update failed', 'the app says the update did not finish', 'and still says so after its start-up check', 'and offers to try the update again',
    'started again by the user, it still says the update did not finish', 'closing the message takes it away and the update is offered again', 'a closed message is not said at the next start', 'the restored version still uninstalls',
    'Windows Installer itself reports the previous version', 'nothing is registered twice', 'after three starts the installation is still what it was', 'the restarted Mesura runs as the signed-in user')
  happy = @(
    'the updater recorded a result', 'the result is success', 'the registry now names the new version', 'the installed Mesura.exe is the new build byte for byte', 'Mesura started again from the installed folder, told which version it was updated from',
    'the restarted app confirms "Updated to <version>"', 'and still says so after its start-up check', 'it does not offer the version it has', 'the success is said once',
    'Windows Installer itself reports the new version', 'nothing is registered twice', 'the restarted Mesura runs as the signed-in user')
}
# The scope is part of the result: a run for all users that installed for one user would otherwise look like one.
foreach ($n in @($mandatory.Keys)) { $mandatory[$n] += "the old build installs $(if ($AllUsers) { 'for all users into Program Files' } else { 'per user' })" }
function Verdict([string]$name) {
  if ($RealSource -or -not $mandatory.ContainsKey($name)) { return }
  $mine = @($results | Where-Object { $_.Contains("[$name]") }); $missing = @($mandatory[$name] | Where-Object { $m = $_; -not @($mine | Where-Object { $_ -like 'PASS*' -and $_.Contains("[$name] $m") }).Count })
  $bad = @($mine | Where-Object { $_ -match '^\s*(FAIL|SKIP)' }).Count
  Check "[$name] VERDICT: all $($mandatory[$name].Count) mandatory conditions hold" ($missing.Count -eq 0 -and $bad -eq 0) $(if ($missing.Count -or $bad) { "$bad FAIL or SKIP; not shown: $($missing -join '; ')" })
}
$strings = Get-Content -Raw -Encoding UTF8 (Join-Path $repo 'src\Mesura.App\Localization\en.json') | ConvertFrom-Json
function Find-Button($scope, [string]$name) { @($scope.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name))) | Where-Object { $_.Current.ControlType -eq $CT::Button }) | Select-Object -First 1 }
# Since 0.4 Settings sits in the dock's "More" menu, a popup whose entries are not in the window's tree until it is open: open it, then pick Settings from the desktop's tree.
function Goto-Settings($root) {
  # The dock can appear a moment after the window: wait for it, and when it never comes say which window was there instead of dying on a null.
  $more = Wait-For { @($root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $strings.'Nav.More'))))[0] } 20
  if (-not $more) {
    # Seen in the Sandbox (Validation Gate 1): the window drawn in full while the element taken from its handle at start lists no descendants. Take the
    # process's window again from the desktop and use that one from here on (the scenarios read $root at script scope).
    $fresh = $A::RootElement.FindFirst($TS::Children, (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $root.Current.ProcessId)))
    if ($fresh) {
      $root = $fresh; $script:root = $fresh
      $more = Wait-For { @($root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $strings.'Nav.More'))))[0] } 10
    }
  }
  if (-not $more) {
    $wins = @($A::RootElement.FindAll($TS::Children, [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { "'$($_.Current.Name)' ($($_.Current.ClassName), pid $($_.Current.ProcessId), responding $((Get-Process -Id $_.Current.ProcessId -ErrorAction SilentlyContinue).Responding))" }) -join '; '
    Save-Screen 'goto-settings-failed'
    throw "Goto-Settings: no '$($strings.'Nav.More')' control in the window '$($root.Current.Name)'. Its texts: $(Texts $root). Top-level windows: $wins"
  }
  $more.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -Milliseconds 700
  $n = $null; $end = (Get-Date).AddSeconds(8)
  while (-not $n -and (Get-Date) -lt $end) { $n = @($A::RootElement.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $strings.'Nav.Settings'))) | Where-Object { $_.Current.ControlType -eq $CT::RadioButton })[0]; if (-not $n) { Start-Sleep -Milliseconds 300 } }
  $n.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds 800
}
function Texts($root) { (@($root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::Text)))) | ForEach-Object { $_.Current.Name }) -join ' | ' }
# The rollback scenario installs a package that is built to fail, so Windows Installer shows "There is a problem with this Windows Installer package. A program run
# as part of the setup did not finish as expected" (error 1722) in a message box, and the transaction waits on it: nothing is rolled back until somebody presses OK.
# This answers it as a user would (tools\msi-window.inc.ps1). While the box is open the install is suspended AFTER its files were written, so the program file on the
# disk is read first: that reading is what shows there was something to roll back. Returns $true once a box was answered.
$script:box = $null
function Dismiss-InstallerError {
  if ($AllUsers -and -not $selfElevated) {
    # The box belongs to the elevated installer: an elevated helper reads the file and presses OK (at most once every few seconds, an elevated start takes a moment).
    if ($script:box -or ((Get-Date) - $script:lastElevatedDismiss).TotalSeconds -lt 4) { return [bool]$script:box }
    $script:lastElevatedDismiss = Get-Date
    $marker = Join-Path $Work 'installer-box.json'
    Invoke-Elevated ". '$PSScriptRoot\msi-window.inc.ps1'; `$b = Get-MsiErrorBox; if (`$b) { `$h = (Get-FileHash -LiteralPath '$install\Mesura.exe' -Algorithm SHA256).Hash; `$c = Push-MsiButton `$b (Get-MsiButton `$b 'OK'); @{ Text = (Get-MsiText `$b); FileHash = `$h; Closed = `$c } | ConvertTo-Json | Set-Content -Encoding UTF8 '$marker' }"
    if (Test-Path $marker) { $script:box = Get-Content -Raw -Encoding UTF8 $marker | ConvertFrom-Json }
    return [bool]$script:box
  }
  $b = Get-MsiErrorBox
  if (-not $b) { return [bool]$script:box }
  $hash = Hash (Join-Path $install 'Mesura.exe')
  if (-not $script:box -and $treeBefore) { $script:changedByInstall = @(Tree-Differences $treeBefore (Tree)) }
  $closed = Push-MsiButton $b (Get-MsiButton $b 'OK')
  if (-not $script:box) { $script:box = [pscustomobject]@{ Text = (Get-MsiText $b); FileHash = $hash; Closed = $closed } }
  elseif ($closed) { $script:box.Closed = $closed }
  $true
}
# Every file of the install folder with its SHA-256: "the previous version is back" means all of them, not one program file.
function Tree { $map = [ordered]@{}; foreach ($f in @(Get-ChildItem -LiteralPath $install -Recurse -File -ErrorAction SilentlyContinue | Sort-Object FullName)) { $map[$f.FullName.Substring($install.Length)] = (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash }; $map }
function Tree-Differences($before, $after) {
  $d = @(); foreach ($k in $before.Keys) { if (-not $after.Contains($k)) { $d += "missing $k" } elseif ($after[$k] -ne $before[$k]) { $d += "changed $k" } }
  foreach ($k in $after.Keys) { if (-not $before.Contains($k)) { $d += "extra $k" } }
  $d
}
# Waits for the installer this script caused to finish, answering its error box. The cleanup must not run over a live transaction: the uninstall gets 1618 and a deleted
# install folder takes away what the rollback is about to put back (S0-09).
function Wait-InstallerIdle([int]$seconds = 180) { [bool](Wait-For { [void](Dismiss-InstallerError); -not (Test-MsiBusy) -and -not @(Get-CimInstance Win32_Process -Filter "Name='msiexec.exe'" | Where-Object { $_.CommandLine -match '/qb!' }).Count } $seconds) }
$script:lastElevatedDismiss = [datetime]::MinValue
function Result-File { $f = Join-Path $data 'updates\update-result.json'; if (Test-Path $f) { Get-Content -Raw $f | ConvertFrom-Json } }
# The installed product is removed with the package of ITS version (the old package cannot remove a newer product, which is what the previous scenario leaves behind).
function Fresh-Install { if (Reg-Version) { Msi 'x' $(if ((Reg-Version) -eq $newInfo.version) { $newMsi } else { $oldMsi }) | Out-Null }; Kill-Mesura; Remove-Install; $code = Msi 'i' $oldMsi "INSTALLFOLDER=`"$install`" $scopeArgs"; if ($code -ne 0) { throw "installing the old build failed ($code); see $Work\msi-i.log" } }

if ($RealSource) { $Scenario = @('happy') }
New-Item -ItemType Directory -Force $Work | Out-Null
$lnkBackup = Join-Path $Work 'Mesura.lnk.bak'; $hadLnk = Test-Path $lnk; if ($hadLnk) { Copy-Item $lnk $lnkBackup -Force }
$oldRunning = Get-Process Mesura -ErrorAction SilentlyContinue; if ($oldRunning) { throw 'Mesura is running; close it first.' }
if (Reg-Version) { throw "Mesura is already installed ($regKey); this check will not touch a real installation." }
Write-Host "Old $($oldInfo.version) -> new $($newInfo.version); work folder $Work"
try {
  foreach ($name in $Scenario) {
    $script:scenarioName = $name
    Write-Host "`n== $name" -ForegroundColor Cyan
    Stop-Server; Fresh-Install
    $installedHash = Hash (Join-Path $install 'Mesura.exe')
    Check "[$name] the old build installs $(if ($AllUsers) { 'for all users into Program Files' } else { 'per user' }) into a folder with spaces and Cyrillic" ((Reg-Version) -eq $oldInfo.version -and (Test-Path (Join-Path $install 'cli\mesura.exe'))) "registry version $(Reg-Version)"
    switch ($name) {
      { $_ -in 'happy', 'resume' } {
        if (-not $RealSource) { Prepare-Server $newMsi; Start-Server $(if ($name -eq 'resume') { 'drop-once' } else { 'ok' }) }
        # The migration case: the Start menu shortcut points at another copy of Mesura (here your own, restored from the backup); the installed copy must point it at itself.
        if ($hadLnk) { Copy-Item $lnkBackup $lnk -Force }
        $p = Start-App; $root = Window-Of $p
        if ($hadLnk) {
          $repointed = Wait-For { [Text.Encoding]::Unicode.GetString([IO.File]::ReadAllBytes($lnk)).Contains($cyrillic) } 30
          Check '[happy] the old shortcut was pointed at the installed copy (a Cyrillic folder; Unicode-safe)' ([bool]$repointed)
        }
        $card = Wait-For { (Texts $root) -match [regex]::Escape(($strings.'Update.Available' -replace '\{0\}', $newInfo.version)) } 40
        Check '[happy] the sidebar offers the new version after the start-up check' ([bool]$card)
        Goto-Settings $root
        $view = Wait-For { Find-Button $root $strings.'Update.ViewUpdate' } 10
        $view.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 2
        $dlg = @($root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::Window))) | Where-Object { $_.Current.ClassName -ne 'Popup' }) | Select-Object -First 1
        Check '[happy] the dialog shows the release notes' ($dlg -and ($RealSource -or ((Texts $dlg) -match 'End-to-end test notes')))
        $go = Find-Button $dlg $strings.'Update.InstallRestart'
        $go.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $confirm = Wait-For { @($root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::Window))) | Where-Object { $_.Current.ClassName -ne 'Popup' -and (Find-Button $_ $strings.'Update.InstallRestart') -and (Texts $_) -match 'Restart Mesura' }) | Select-Object -First 1 } 60
        Check '[happy] after the verified download Mesura asks to restart' ([bool]$confirm)
        (Find-Button $confirm $strings.'Update.InstallRestart').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $closed = Wait-For { $p.Refresh(); $p.HasExited } 30
        Check '[happy] the app closes itself so the installer can replace it' ([bool]$closed)
        $done = Wait-For { (Result-File) } 240
        Check '[happy] the updater recorded a result' ([bool]$done) "$($done.status) $($done.reason)"
        Check '[happy] the result is success' ($done.status -eq 'succeeded')
        Check '[happy] the registry now names the new version (read independently)' ((Reg-Version) -eq $newInfo.version) "registry $(Reg-Version)"
        Check '[happy] the installed Mesura.exe is the new build byte for byte' ((Hash (Join-Path $install 'Mesura.exe')) -eq (Hash $payloadExe) -and (Hash (Join-Path $install 'Mesura.exe')) -ne $installedHash)
        $running = Wait-For { Test-Mesura | Select-Object -First 1 } 60
        Check '[happy] Mesura started again from the installed folder, told which version it was updated from' ($running -and $running.CommandLine -match "--updated-from $([regex]::Escape($oldInfo.version))(\s|`"|$)") "$($running.ExecutablePath) $($running.CommandLine)"
        if ($running) { $level = [Tok]::Elevated([int]$running.ProcessId); $results.Add("      INFO [$name] the restarted Mesura is $(if ($level -eq 0) { 'NOT elevated' } elseif ($level -eq 1) { 'ELEVATED' } else { 'of higher integrity than this script (elevated)' })") }
        $again = if ($running) { Get-Process -Id $running.ProcessId -ErrorAction SilentlyContinue } else { $null }
        if ($running) { Check-Restarted $running $level }
        $products = @(Mesura-Products); $state = Installer-State $products[0]; $all = @(Registrations)
        Check '[happy] Windows Installer itself reports the new version, in the scope it was installed for' ($products.Count -eq 1 -and $state -like "state 5, version $(($newInfo.version -split '-')[0])*, $(if ($AllUsers) { 'all users' } else { 'this user' })") $state
        Check '[happy] nothing is registered twice: one entry in the programs list, one product, for this user and all users together' ($all.Count -eq 2) ($all -join '; ')
        if ($again -and ($level -eq 0 -or $selfElevated)) {
          $again.Refresh(); $d = (Get-Date).AddSeconds(30); while ($again.MainWindowHandle -eq 0 -and (Get-Date) -lt $d) { Start-Sleep -Milliseconds 300; $again.Refresh() }
          Start-Sleep 4; $root2 = Window-Of $again
          $says = Wait-For { (Texts $root2) -match [regex]::Escape(($strings.'Update.Done' -replace '\{0\}', $newInfo.version)) } 20
          Check '[happy] the restarted app confirms "Updated to <version>"' ([bool]$says) $(if ($says) { '' } else { "expected $($newInfo.version); the window says: $(Texts $root2)" })
          Start-Sleep 12; $now = Texts $root2; $done2 = [regex]::Escape(($strings.'Update.Done' -replace '\{0\}', $newInfo.version))
          Check '[happy] and still says so after its start-up check for updates' ($now -match $done2) $(if ($now -notmatch $done2) { "the window now says: $now" })
          Check '[happy] it does not offer the version it has, and says nothing about a failure' ($now -and $now -notmatch [regex]::Escape($strings.'Update.AvailableHint') -and $now -notmatch [regex]::Escape($strings.'Update.FailedTitle'))
          Kill-Mesura; $root3 = Start-Again; Start-Sleep 8; $now = Texts $root3
          Check '[happy] the success is said once: not at the next start' ($now -and $now -notmatch $done2 -and -not (Result-File))
        }
        Check '[happy] the user data folder was left as it was (settings file still holds the language)' ((Get-Content -Raw (Join-Path $data 'Setup\app-settings.json')) -match '"Language"')
        if ($name -eq 'resume') {
          $log = Get-Content -Raw $script:serverLog
          Check '[resume] the server cut the download a third of the way in' ($log -match 'dropped Mesura-\S+\.msi after a third')
          Check '[resume] the app asked for the rest with a Range request and got it (206)' ($log -match '206 Mesura-\S+\.msi')
          Check '[resume] the package was not fetched whole a second time' (-not ($log -match '(?s)dropped.*200 Mesura-\S+\.msi'))
        }
      }
      'killed' {
        # The installer's client process (msiexec started by the updater) is killed a few seconds into the install. What may happen is up to Windows Installer; what must not
        # is a half-installed Mesura, a second ghost product, an app that does not come back, or a recorded result that contradicts what is installed.
        $marker = Join-Path $Work 'killed.txt'
        if ($AllUsers) {
          # The installer of a machine-wide update is elevated: its command line is not readable from here, and an elevated start takes longer than the install, so a watcher is started first.
          $watch = "`$m = '$marker'; `$end = (Get-Date).AddSeconds(300); while ((Get-Date) -lt `$end) { `$v = Get-CimInstance Win32_Process -Filter ""Name='msiexec.exe'"" | Where-Object { `$_.CommandLine -match '/qb!' } | Select-Object -First 1; if (`$v) { Start-Sleep -Milliseconds 700; Stop-Process -Id `$v.ProcessId -Force; Set-Content `$m `$v.CommandLine; break }; Start-Sleep -Milliseconds 50 }"
          Start-Process powershell -ArgumentList '-NoProfile', '-NonInteractive', '-EncodedCommand', ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($watch))) -Verb RunAs -WindowStyle Hidden
        }
        Prepare-Server $newMsi; Start-Server
        $p = Start-App; $root = Window-Of $p
        Wait-For { (Texts $root) -match [regex]::Escape(($strings.'Update.Available' -replace '\{0\}', $newInfo.version)) } 40 | Out-Null
        Goto-Settings $root; (Find-Button $root $strings.'Update.ViewUpdate').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 2
        $dlg = @($root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::Window))) | Where-Object { $_.Current.ClassName -ne 'Popup' }) | Select-Object -First 1
        (Find-Button $dlg $strings.'Update.InstallRestart').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $confirm = Wait-For { @($root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::Window))) | Where-Object { $_.Current.ClassName -ne 'Popup' -and (Find-Button $_ $strings.'Update.InstallRestart') -and (Texts $_) -match 'Restart Mesura' }) | Select-Object -First 1 } 90
        (Find-Button $confirm $strings.'Update.InstallRestart').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $victim = $null; $until = (Get-Date).AddSeconds($(if ($AllUsers) { 0 } else { 180 })); while (-not $victim -and (Get-Date) -lt $until) { $victim = Get-CimInstance Win32_Process -Filter "Name='msiexec.exe'" | Where-Object { $_.CommandLine -match '/qb!' } | Select-Object -First 1; if (-not $victim) { Start-Sleep -Milliseconds 50 } }
        if ($AllUsers) { $victim = Wait-For { if (Test-Path $marker) { [pscustomobject]@{ ProcessId = 0; CommandLine = (Get-Content $marker -Raw) } } } 240 }
        Check '[killed] the updater started the installer' ([bool]$victim)
        if ($victim -and $victim.ProcessId -gt 0) { Start-Sleep -Milliseconds 700; Kill-Pid $victim.ProcessId; $results.Add("      INFO [killed] killed msiexec $($victim.ProcessId): $($victim.CommandLine)") }
        $done = Wait-For { Result-File } 240
        Start-Sleep 45   # the Windows Installer service may still be finishing or rolling back
        $reg = Reg-Version; $now = Hash (Join-Path $install 'Mesura.exe')
        $isOld = ($reg -eq $oldInfo.version -and $now -eq $installedHash); $isNew = ($reg -eq $newInfo.version -and $now -eq (Hash $payloadExe))
        Check '[killed] what is installed is a whole old Mesura or a whole new one, never a mix' ($isOld -or $isNew) "registry $reg; Mesura.exe is $(if ($isOld) { 'the old build' } elseif ($isNew) { 'the new build' } else { 'neither' })"
        $products = @(Mesura-Products); Check '[killed] exactly one Mesura product is registered with Windows Installer' ($products.Count -eq 1) ($products -join ', ')
        Check '[killed] the updater recorded a result' ([bool]$done) "$($done.status) $($done.reason) code $($done.exitCode)"
        Check '[killed] the recorded result agrees with what is installed' ($done -and (($done.status -eq 'succeeded' -and $isNew) -or ($done.status -ne 'succeeded' -and $isOld))) "$($done.status) / installed $reg"
        $back = Wait-For { Test-Mesura | Select-Object -First 1 } 60
        Check '[killed] Mesura runs again from the installed folder' ([bool]$back)
        if ($back) { Start-Sleep 5; $level = [Tok]::Elevated([int]$back.ProcessId); if ($level -eq 0) { $again = Get-Process -Id $back.ProcessId; $again.Refresh(); $root2 = Window-Of $again; $results.Add("      INFO [killed] the restarted app says: " + ((Texts $root2) -split ' \| ' | Where-Object { $_ -match 'update|Updat' } | Select-Object -First 3) -join ' / ') } }
      }
      'tampered' {
        Prepare-Server $newMsi -Tamper; Start-Server
        $p = Start-App; $root = Window-Of $p; Start-Sleep 14
        $t = Wait-For { Texts $root } 20   # an empty reading would make "not offered" pass on nothing
        Check '[tampered] the window could be read (its texts are not empty)' ([bool]$t)
        Check '[tampered] a manifest changed after signing is NOT offered' ($t -and -not ($t -match [regex]::Escape($strings.'Update.AvailableHint')) -and -not ($t -match '9\.9\.9'))
        Check '[tampered] the installed version is untouched' ((Reg-Version) -eq $oldInfo.version -and (Hash (Join-Path $install 'Mesura.exe')) -eq $installedHash)
        Goto-Settings $root; (Find-Button $root $strings.'Update.CheckNow').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 4
        Check '[tampered] Check now says the information failed verification' ((Texts $root) -match [regex]::Escape($strings.'Update.Refused'))
      }
      'corrupt' {
        Prepare-Server $newMsi; Start-Server 'corrupt-msi'
        $p = Start-App; $root = Window-Of $p
        Wait-For { (Texts $root) -match [regex]::Escape(($strings.'Update.Available' -replace '\{0\}', $newInfo.version)) } 40 | Out-Null
        Goto-Settings $root; (Find-Button $root $strings.'Update.ViewUpdate').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 2
        $dlg = @($root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::Window))) | Where-Object { $_.Current.ClassName -ne 'Popup' }) | Select-Object -First 1
        (Find-Button $dlg $strings.'Update.InstallRestart').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $bad = Wait-For { (Texts $dlg) -match [regex]::Escape($strings.'Update.Corrupt') } 90
        Check '[corrupt] a damaged download is detected and reported' ([bool]$bad)
        Check '[corrupt] the damaged file was deleted, nothing was installed' (-not (Test-Path (Join-Path $data "updates\Mesura-$($newInfo.version)-x64.msi")) -and (Reg-Version) -eq $oldInfo.version)
        Check '[corrupt] the app is still running' (-not $p.HasExited)
      }
      'offline' {
        $p = Start-App -online:$false; $root = Window-Of $p; Start-Sleep 12
        Check '[offline] the app starts and keeps working with the update server unreachable' (-not $p.HasExited -and $p.MainWindowHandle -ne 0)
        Goto-Settings $root; (Find-Button $root $strings.'Update.CheckNow').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 4
        Check '[offline] Check now says it could not reach the server' ((Texts $root) -match [regex]::Escape($strings.'Update.Offline'))
      }
      'rollback' {
        if (-not (Test-Path $failMsi)) { Write-Host 'no FAILTEST package: skipped'; $results.Add('SKIP  [rollback] no FAILTEST package in the new folder'); continue }
        Prepare-Server $(if ($Sabotage -eq 'no-failure') { $newMsi } else { $failMsi }); Start-Server
        $p = Start-App; $root = Window-Of $p
        Wait-For { (Texts $root) -match [regex]::Escape(($strings.'Update.Available' -replace '\{0\}', $newInfo.version)) } 40 | Out-Null
        Goto-Settings $root; (Find-Button $root $strings.'Update.ViewUpdate').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 2
        $dlg = @($root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::Window))) | Where-Object { $_.Current.ClassName -ne 'Popup' }) | Select-Object -First 1
        (Find-Button $dlg $strings.'Update.InstallRestart').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $confirm = Wait-For { @($root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::Window))) | Where-Object { $_.Current.ClassName -ne 'Popup' -and (Find-Button $_ $strings.'Update.InstallRestart') -and (Texts $_) -match 'Restart Mesura' }) | Select-Object -First 1 } 60
        $treeBefore = Tree; $productsBefore = @(Mesura-Products); $stateBefore = Installer-State $productsBefore[0]; $registeredBefore = @(Registrations); $settingsBefore = Settings-Kept
        $script:box = $null; $script:changedByInstall = @(); $confirmedAt = Get-Date
        (Find-Button $confirm $strings.'Update.InstallRestart').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $boxSeen = Wait-For { (Dismiss-InstallerError) -or (Result-File) } 240
        Check '[rollback] the installer failed in front of the user: its error box appeared and was answered with OK' ($boxSeen -and $script:box -and $script:box.Closed) "$(if ($script:box) { "closed by $($script:box.Closed): $($script:box.Text)" } else { 'no box' })"
        Check '[rollback] the failing install HAD replaced the program: while its box was open, Mesura.exe on the disk was the new build' ($script:box -and $script:box.FileHash -eq (Hash $payloadExe)) "$(if ($script:box) { if ($script:box.FileHash -eq $installedHash) { 'it was still the old build: nothing to roll back' } else { "$($script:box.FileHash); $($script:changedByInstall.Count) files differed from before the update" } })"
        $done = Wait-For { [void](Dismiss-InstallerError); (Result-File) } 240
        Check '[rollback] the failed install is recorded as failed and rolled back' ($done.status -eq 'failed' -and $done.reason -eq 'installer-failed-rolled-back' -and $done.exitCode -eq 1603) "$($done.status) $($done.reason) code $($done.exitCode)"
        # Mesura is started again as soon as the result is written: its window is read at once, as the user sees it, and again after its own start-up check for updates (5 s).
        $again = Wait-For { Test-Mesura | Where-Object { $_.CreationDate -gt $confirmedAt } | Select-Object -First 1 } 60
        if ($again) {
          $level = [Tok]::Elevated([int]$again.ProcessId); $results.Add("      INFO [rollback] the restarted Mesura is $(if ($level -eq 0) { 'NOT elevated' } else { 'ELEVATED' })")
          if ($level -eq 0 -or $selfElevated) {
            $w = Get-Process -Id $again.ProcessId; $d = (Get-Date).AddSeconds(40); while ($w.MainWindowHandle -eq 0 -and (Get-Date) -lt $d) { Start-Sleep -Milliseconds 200; $w.Refresh() }
            Check '[rollback] the restarted Mesura shows its window' ($w.MainWindowHandle -ne 0)
            $root2 = Window-Of $w; $said = [regex]::Escape($strings.'Update.FailedTitle')
            $says = [bool](Wait-For { (Texts $root2) -match $said } 30); Save-Screen "rollback-restarted$(if ($Sabotage) { "-$Sabotage" })"
            Check '[rollback] the app says the update did not finish' $says $(if (-not $says) { "the window says: $(Texts $root2)" })
            Start-Sleep 15; $now = Texts $root2
            Check '[rollback] and still says so after its start-up check for updates (the user has time to read it)' ($now -match $said) $(if ($now -notmatch $said) { "the window now says: $now" })
            # The same update is waiting (the server offers it): the message says how to try again instead of giving way to the offer.
            Check '[rollback] and offers to try the update again, without the ordinary offer in its place' ($now -match [regex]::Escape($strings.'Update.FailedRetry') -and $now -notmatch [regex]::Escape($strings.'Update.AvailableHint')) $(if ($now -notmatch [regex]::Escape($strings.'Update.FailedRetry')) { "the window now says: $now" })
          }
        }
        Check '[rollback] the Windows Installer transaction is over' (Wait-InstallerIdle)
        if ($Sabotage -eq 'changed-file') { $f = Get-ChildItem -LiteralPath $install -Recurse -File | Where-Object { $_.Extension -notin '.exe', '.dll' } | Select-Object -First 1; [IO.File]::AppendAllText($f.FullName, ' '); $results.Add("      INFO [rollback] SABOTAGE: one character added to $($f.FullName)") }
        $ghost = 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{00000000-0000-0000-0000-00000000E2E0}'
        if ($Sabotage -eq 'ghost-registration') { New-Item $ghost -Force | Out-Null; Set-ItemProperty $ghost DisplayName 'Mesura'; Set-ItemProperty $ghost DisplayVersion '9.9.9'; $results.Add('      INFO [rollback] SABOTAGE: a second Mesura added to the list of installed programs') }
        Check '[rollback] the previous version is back: registry (read independently)' ((Reg-Version) -eq $oldInfo.version) "registry $(Reg-Version)"
        $nowHash = Hash (Join-Path $install 'Mesura.exe')
        Check '[rollback] the previous Mesura.exe is back byte for byte, and it is not the new build' ($nowHash -eq $installedHash -and $nowHash -ne (Hash $payloadExe))
        $diff = @(Tree-Differences $treeBefore (Tree))
        Check '[rollback] every file of the install folder is what it was before the update (none missing, changed or left over)' ($treeBefore.Count -gt 5 -and $diff.Count -eq 0) "$($treeBefore.Count) files; $($diff -join ', ')"
        $products = @(Mesura-Products)
        Check '[rollback] the product registered with Windows Installer is the one from before, and only it (no ghost of the failed package)' ($products.Count -eq 1 -and "$products" -eq "$productsBefore") ($products -join ', ')
        $state = Installer-State $products[0]; $all = @(Registrations)
        Check '[rollback] Windows Installer itself reports the previous version as installed, in the same scope as before' ($state -eq $stateBefore -and $state -like "state 5, version $(($oldInfo.version -split '-')[0])*, $(if ($AllUsers) { 'all users' } else { 'this user' })") "$state; before: $stateBefore"
        Check '[rollback] nothing is registered twice: one entry in the programs list and one product, for this user and all users together, the same as before' ($all.Count -eq 2 -and "$all" -eq "$registeredBefore") ($all -join '; ')
        Check '[rollback] Mesura was started again from the installed folder, told that the update failed' ($again -and $again.CommandLine -match '--update-failed') "$($again.CommandLine)"
        if ($again) { Check-Restarted $again ([Tok]::Elevated([int]$again.ProcessId)) }
        if ($again -and ($level -eq 0 -or $selfElevated)) {
          # The user closes Mesura without having acted on the message, and opens it later: it is not lost. Closed, it goes away and stays away.
          Kill-Mesura; $root3 = Start-Again; Start-Sleep 15; $now = Texts $root3
          Check '[rollback] started again by the user, it still says the update did not finish' ($now -match $said) $(if ($now -notmatch $said) { "the window says: $now" })
          $close = @($root3.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $strings.'Common.Dismiss'))) | Where-Object { $_.Current.ControlType -eq $CT::Button -and -not $_.Current.IsOffscreen }) | Select-Object -First 1
          if ($close) { $close.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 2 }
          $now = Texts $root3
          Check '[rollback] closing the message takes it away and the update is offered again' ($close -and $now -and $now -notmatch $said -and $now -match [regex]::Escape($strings.'Update.AvailableHint') -and -not (Result-File)) $(if ($now -match $said -or -not $close) { "button found: $([bool]$close); the window says: $now" })
          Kill-Mesura; $root3 = Start-Again; Start-Sleep 8; $now = Texts $root3
          Check '[rollback] a closed message is not said at the next start' ($now -and $now -notmatch $said)
          # Started three times by now (by the updater and twice by the user): nothing about the installation or the user's settings may have moved.
          $responds = @(Test-Mesura).Count -eq 1 -and (Get-Process -Id (Test-Mesura)[0].ProcessId).Responding; Kill-Mesura
          $diff = @(Tree-Differences $treeBefore (Tree)); $cli = Ask-Cli; $same = "$(Registrations)" -eq "$registeredBefore" -and (Reg-Version) -eq $oldInfo.version; $kept = Settings-Kept; $sameSettings = $kept -eq $settingsBefore -and $kept -match '"Language":"en"'
          Check '[rollback] after three starts the installation is still what it was: files, registration, settings, the window responds, and its command line names the previous version' ($responds -and $diff.Count -eq 0 -and $same -and $sameSettings -and $cli -match "Installed $(if ($AllUsers) { 'machine' } else { 'user' })-wide in .*version $([regex]::Escape($oldInfo.version))\.") "responds $responds; files: $($diff -join ', '); registration unchanged $same; settings unchanged $sameSettings$(if (-not $sameSettings) { " (before $settingsBefore, now $kept)" }); it says: $($cli -replace '\s+', ' ')"
        }
        if ($Sabotage -eq 'ghost-registration') { Remove-Item $ghost -Force }
        # The restored version is a whole installation: it still uninstalls, and nothing is left.
        Kill-Mesura
        $code = Msi 'x' $oldMsi
        Check '[rollback] the restored version still uninstalls: exit 0, folder and registration gone' ($code -eq 0 -and -not (Test-Path -LiteralPath $install) -and -not (Reg-Version) -and @(Mesura-Products).Count -eq 0) "exit $code"
      }
    }
    Stop-Server; Kill-Mesura
    Verdict $name
  }
}
finally {
  # A transaction still running (a scenario that stopped half way) is waited for before anything is removed.
  $idle = Wait-InstallerIdle
  Restore-TestEnvironment
  if (-not $idle) { Check '[cleanup] the Windows Installer finished' $false 'still running after 3 minutes: the install folder is left as it is' }
  Stop-Server; Kill-Mesura
  if ($AllUsers) { Invoke-Elevated "Get-CimInstance Win32_Process | Where-Object { `$_.Name -eq 'msiexec.exe' -and `$_.CommandLine -match '/qb!' } | ForEach-Object { Stop-Process -Id `$_.ProcessId -Force -ErrorAction SilentlyContinue }; Get-CimInstance Win32_Process | Where-Object { `$_.ExecutablePath -like 'C:\ProgramData\MesuraUpdates\*' } | ForEach-Object { Stop-Process -Id `$_.ProcessId -Force -ErrorAction SilentlyContinue }"; Start-Sleep 10 }
  Remove-Item Env:MESURA_DATA_DIR, Env:MESURA_UPDATE_BASE -ErrorAction SilentlyContinue
  if (Reg-Version) {
    $latest = if ((Reg-Version) -eq $newInfo.version) { $newMsi } else { $oldMsi }
    $code = Msi 'x' $latest; $results.Add("      cleanup: uninstall exit $code; registry now '$(Reg-Version)'; install folder exists: $(Test-Path $install)")
    if ((Reg-Version)) { $code = Msi 'x' $(if ($latest -eq $newMsi) { $oldMsi } else { $newMsi }); $results.Add("      cleanup (second attempt): exit $code") }
  }
  if ($idle) { Remove-Install }
  if ($hadLnk) { Copy-Item $lnkBackup $lnk -Force } elseif (Test-Path $lnk) { Remove-Item $lnk -Force }
  Write-Host "`nStart menu shortcut restored: $(if ($hadLnk) { (New-Object -ComObject WScript.Shell).CreateShortcut($lnk).TargetPath } else { 'none before, none now' })"
  if ($Report) { $results | Set-Content -Encoding UTF8 $Report }
}
Write-Host "`n$(@($results | Where-Object { $_ -like 'PASS*' }).Count) passed, $(@($results | Where-Object { $_ -like 'FAIL*' }).Count) FAILED. Work folder: $Work"
if ($failed) { exit 1 }
