# Starts one test scenario inside Windows Sandbox, a disposable Windows that is thrown away when its window closes.
# It is the only place the installer, the power plans and the network experiments are meant to run: never on the PC you use.
#
#   powershell -ExecutionPolicy Bypass -File tools\sandbox\Start-MesuraSandbox.ps1 -Scenario installer-moves -Packages <folder made by make-test-packages.ps1> [-Out <folder for results>]
#
# Scenarios (tools\sandbox\inside\<name>.ps1):
#   installer-moves   per-user and all-users installs, update, uninstall and the move between them (docs/hardware-test-plan-0.5.md A2, A4, A5)
#   installer-wizard  what the real wizard shows when Mesura is already installed for the other scope (pages read with UI Automation, screenshots, cancelled)
#   installer-cancel  Cancel pressed for real: in the wizard, in the middle of a first install, and in the middle of an update over the older build; and an update that fails; each for one user and for all users (packages: a = older, b = newer, two different builds)
#   nvpi-elevated     an elevated Mesura and NVIDIA Profile Inspector in a per-user winget folder: real access lists, the unelevated shell token, a genuine release verified and staged (packages made by tools\sandbox\make-nvpi-packages.ps1)
#   stable-upgrade    1.0.0 Stable over 1.0.0-rc1 and over 0.9.0, its Russian transform, and the installed Release build ignoring MESURA_EXPERIMENTAL (packages: a = 0.9.0, b = Stable, c = 1.0.0-rc1)
#   rc-msi            the 1.0 release candidate's one installer for English and Russian, uninstall and reinstall, the wizard in both languages, and the update 0.9.0 -> candidate (packages: a = 0.9.0, b = the candidate)
#   stable-ops        the e2e scripts for real Windows in one go: install lifecycle with a failed update, all-users install/update/uninstall, per-user and machine-wide operations, power plans
#   already-set       a setting asked for in Mesura that already held the wanted value: is it saved, restored on another Windows and undone there; two runs, the second with -Carry, as below
#   backup-roundtrip  a PC setup from one Windows to another: started once, this Windows is set up and saved (results\carry); started again with -Carry <that folder>, a fresh Windows opens the setup, runs it, is compared with the first one by Windows' own tools, and is undone (packages.json: cli; plus a copy of windows.catalog.json)
#   backup-apps       the same way, for the apps a PC setup may remove: saved by this build and by 1.0.0, restored on a Windows with other apps, unconfirmed, confirmed, undone, killed and repeated, and in the window (packages.json: cli, old; plus en.json and ru.json)
#   level-ui          a whole level through the windows only: applied and saved by this build's window on a first Windows, opened and run by the window of the published 1.0.0 (and of this build) on a second one started with -Carry; the packages of level-files
#   update            the update from one real build to the next with real packages (artifacts\sandbox-update: a\ = 0.5.5, b\ = 0.6.0): installer lifecycle with a failed update, then what the user keeps (data byte for byte, history readable and revertible by the newer build, downgrade refused)
#   update-flow       the app's own update flow through the window between two real builds with a signed local manifest: happy, tampered, corrupt, offline, rollback (tools\e2e-update.ps1 -Staged; the staged folders come from tools\e2e-update-stage.ps1)
#   update-flow-allusers   the same five scenarios with Mesura installed for all users (Program Files, the elevated updater), then three runs of the rollback with something broken on purpose, which must be judged as failed
#   verify-kit        the owner's read-only verifier (tools\tester\Verify-MesuraApplied.ps1) on real Windows: unapplied, applied, tampered and reverted profiles must each be told apart (needs a packages folder with packages.json whose cli points at mesura.exe)
#   profile-cycle     the owner's supervised rollback cycle (tools\tester\Test-ProfileCycle.ps1): apply Maximum performance, undo it, prove the undo, apply the same operations again, prove that (same packages folder as verify-kit)
#   field             the field kit (tools\field) end to end: an elevated survey, the real profile cycle for both profiles, the reboot test up to its restart, the scenarios that must say not available, the merger; packages = artifacts\field-kit
#   config-undo-ui    undo of an app-settings restore through the window (Backups > App settings): cancel, restore, undo, byte for byte, on Discord and Vencord settings files made by hand
#   admin-start       Mesura's start-up with administrator rights by default on a real all-users install: shortcut, one process, hand-over, --exit, --no-elevate, the command line, data after uninstall (docs/admin-start-0.7.md)
#   discord-vencord   Discord and Vencord through Mesura on a clean Windows with network: brings winget (App Installer) first, installs, the stub state before Discord's first start, the first start (never signed in), config export/import, repeats, Autoruns; nothing is faked when a step cannot run (packages = a folder with packages.json whose cli points at mesura.exe)
#   spotify-uac-off   product quality S-01: the Apps card, the PC setup preview and mesura apps install where every program runs elevated (the sandbox user, as with UAC off): Spotify refused before winget starts, Telegram still installs, the real winget token, winget's own refusal as the control
#   bcd-language      product quality S-03: bcdedit's real listing, Mesura's apply and Undo of the timer and hypervisor elements, and bcdedit's own en-US and ru-RU resources (the Russian language pack is installed in the sandbox)
#   import-interrupted  mesura config import ended in the middle for real: the interrupted record at the next start, and its Undo through the window, byte for byte (packages: Mesura.exe and cli\mesura.exe)
#   setup-interrupted a PC setup killed twice, and one stopped with Cancel, continued and undone through the window on a real registry; two command lines at the same moment (packages: Mesura.exe, cli\mesura.exe, windows.catalog.json, en.json, ru.json)
#   start-dialog  the question about administrator rights at start answered with "continue", from a user folder and from Program Files: is Mesura still there afterwards (packages: as for preferences-file)
#   preferences-file  Mesura's own preferences file damaged, held, gone or not writable, with the window opened, a switch pressed and Repair or Try again used; compared byte for byte (packages: as above)
#   bonus-cursors     the bonus cursor pack (mesura bonus cursors) on a real registry, user32 and disk: apply, again, a role changed by hand, restore, and the registry equal to the snapshot from before (packages = a folder with packages.json whose cli points at mesura.exe)
#   profiles          the 0.6 optimization levels on real Windows: hardware profile vs Windows, plan, apply, independent read-back, second apply, revert (tools\e2e-profiles.ps1)
#   power-plans       the two Mesura power plans on a real powercfg (A1)
#   dscp              QoS policy creation, removal and a packet capture of marked traffic (docs/dscp-research-0.5.md)
#   nvcleanstall-ui   installs NVCleanstall (artifacts\sandbox\nvcleanstall) and records its window with UI Automation and screenshots
#   nvcleanstall-automate   Mesura's own automation (mesura setup nvcleanstall-ui) drives the real NVCleanstall window up to its Finished page; nothing is installed
#   shell             opens the sandbox with the folders mapped and runs nothing (to look around by hand)
#
# -NoSmartAppControl turns Smart App Control off inside the sandbox first (tools\sandbox\inside\start.ps1): each install of an unsigned package then takes seconds instead of two minutes.
# -Clock <time> sets the clock inside the sandbox (for a package set whose test manifests have expired).
#
# What is shared with the host: this repository's tools folder and the packages folder, both READ ONLY; the results folder, writable. Networking is on (the DSCP scenario and winget
# need it). The sandbox has no GPU: nothing about NVIDIA or AMD can be tested in it, and its network adapter is virtual, so adapter-tuning writes are NOT covered either.
param(
  [Parameter(Mandatory = $true)][ValidateSet('start-dialog', 'installer-moves', 'installer-wizard', 'installer-cancel', 'nvpi-elevated', 'rc-msi', 'stable-upgrade', 'stable-ops', 'already-set', 'backup-roundtrip', 'backup-apps', 'level-files', 'level-ui', 'update', 'update-flow', 'update-flow-allusers', 'verify-kit', 'profile-cycle', 'field', 'bonus-cursors', 'discord-vencord', 'import-interrupted', 'setup-interrupted', 'preferences-file', 'spotify-uac-off', 'bcd-language', 'config-undo-ui', 'admin-start', 'profiles', 'power-plans', 'dscp', 'nvcleanstall-ui', 'nvcleanstall-automate', 'shell')][string]$Scenario,
  [Parameter(Mandatory = $true)][string]$Packages,
  [string]$Out = '',
  [string]$Carry = '',   # a folder from an earlier scenario's results, shared read only as C:\Host\carry
  [switch]$NoSmartAppControl,
  [string]$Clock = ''
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$sandboxExe = Join-Path $env:WINDIR 'System32\WindowsSandbox.exe'
if (-not (Test-Path $sandboxExe)) { throw 'Windows Sandbox is not enabled on this PC (the feature Containers-DisposableClientVM, then a restart).' }
if (Get-Process WindowsSandbox, WindowsSandboxClient -ErrorAction SilentlyContinue) { throw 'A Windows Sandbox is already running: close it first (only one can run).' }
# A finished sandbox whose window was left open (or killed) still counts: a second one then never runs the scenario and no results appear (seen 2026-11-03). The Windows Sandbox command line lists and stops them.
$wsb = Get-Command wsb.exe -ErrorAction SilentlyContinue
if ($wsb) { $running = @(& $wsb.Source list 2>$null | Where-Object { $_ -match '^[0-9a-f-]{36}$' }); if ($running.Count -gt 0) { throw "A Windows Sandbox is still running ($($running -join ', ')): close its window, or run 'wsb stop --id <id>', wait ten seconds, and start again." } }
$Packages = (Resolve-Path $Packages).Path
if (-not $Out) { $Out = Join-Path $env:TEMP "mesura-sandbox-results-$(Get-Date -Format yyyyMMdd-HHmmss)" }
$Out = [IO.Path]::GetFullPath($Out)   # a relative folder is not mapped by Windows Sandbox: the scenario then runs and its results never reach this PC (seen 2026-11-03)
# The report is appended to: one left from an earlier run would be read as this run's.
if (Test-Path (Join-Path $Out 'report.txt')) { throw "$Out already holds a report.txt from an earlier run: choose an empty results folder." }
New-Item -ItemType Directory -Force $Out | Out-Null
$wsb = Join-Path $Out "$Scenario.wsb"
$command = if ($Scenario -eq 'shell') { 'explorer.exe C:\Host\out' } else { "powershell -ExecutionPolicy Bypass -NoExit -File C:\Host\tools\sandbox\inside\start.ps1 -Scenario $Scenario$(if ($NoSmartAppControl) { ' -NoSmartAppControl' })$(if ($Clock) { " -Clock $([DateTimeOffset]::Parse($Clock, [Globalization.CultureInfo]::InvariantCulture).UtcDateTime.ToString('s'))Z" })" }
$carried = if ($Carry) { "    <MappedFolder><HostFolder>$((Resolve-Path $Carry).Path)</HostFolder><SandboxFolder>C:\Host\carry</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>`n" } else { '' }
$xml = @"
<Configuration>
  <VGpu>Disable</VGpu>
  <Networking>Enable</Networking>
  <MemoryInMB>4096</MemoryInMB>
  <MappedFolders>
    <MappedFolder><HostFolder>$($repo)\tools</HostFolder><SandboxFolder>C:\Host\tools</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
    <MappedFolder><HostFolder>$Packages</HostFolder><SandboxFolder>C:\Host\packages</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
$carried    <MappedFolder><HostFolder>$Out</HostFolder><SandboxFolder>C:\Host\out</SandboxFolder><ReadOnly>false</ReadOnly></MappedFolder>
  </MappedFolders>
  <LogonCommand><Command>$command</Command></LogonCommand>
</Configuration>
"@
Set-Content $wsb $xml -Encoding UTF8
Write-Output "Starting Windows Sandbox for '$Scenario'. Results will be in $Out (report.txt)."
Start-Process $wsb


