# The first script inside Windows Sandbox: starts one scenario (tools\sandbox\inside\<Scenario>.ps1) and always leaves an end marker, so the host knows at once when a scenario died
# instead of waiting for its time limit. Started by tools\sandbox\Start-MesuraSandbox.ps1.
#
# -NoSmartAppControl turns Smart App Control off in THIS disposable Windows before the scenario starts. Measured 2026-12-23 (Sandbox build 26100, Smart App Control in evaluation mode):
# Windows Installer stands still for about 122 s at "SOFTWARE RESTRICTION POLICY: Verifying package" in every install of an unsigned package; the same package installs in 127 s with it
# and in 5 to 6 s without it. Nothing else differs. The state before and after goes into sandbox.json beside the report. Never on a real PC: there it can't be turned on again.
#
# -Clock <UTC time> sets this disposable Windows' clock first: a package set whose test manifests have expired (they are valid for two days) can then be run again as it was, without signing anew.
param([Parameter(Mandatory = $true)][string]$Scenario, [switch]$NoSmartAppControl, [string]$Clock = '')
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'This runs only inside Windows Sandbox (user WDAGUtilityAccount).' }
$out = 'C:\Host\out'
$policy = 'HKLM:\SYSTEM\CurrentControlSet\Control\CI\Policy'
function Sac-State { (Get-ItemProperty $policy -ErrorAction SilentlyContinue).VerifiedAndReputablePolicyState }
$facts = [ordered]@{
  scenario = $Scenario; started = (Get-Date).ToString('s'); build = [string][Environment]::OSVersion.Version; processors = [Environment]::ProcessorCount
  smartAppControlAsShipped = Sac-State; smartAppControlTurnedOff = $false; smartAppControl = $null
}
if ($NoSmartAppControl) {
  try {
    Set-ItemProperty $policy VerifiedAndReputablePolicyState 0 -Type DWord -ErrorAction Stop
    '' | & "$env:WINDIR\System32\CiTool.exe" --refresh --json | Out-Null
    $facts.smartAppControlTurnedOff = ($LASTEXITCODE -eq 0 -and (Sac-State) -eq 0)
  } catch { $facts.smartAppControlError = "$_" }   # the scenario then runs with it, slower and just as valid
}
$facts.smartAppControl = Sac-State
# No notifications here: one ("Energy saver is on", 2026-12-24) took the keyboard from Mesura in the middle of a check, and the key pressed there opened Windows' Settings.
$toasts = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\PushNotifications'; New-Item $toasts -Force | Out-Null; Set-ItemProperty $toasts ToastEnabled 0 -Type DWord
if ($Clock) {
  $wanted = [DateTimeOffset]::Parse($Clock, [Globalization.CultureInfo]::InvariantCulture).LocalDateTime
  # Nothing may put it right again half way. Stopping the services was not enough: a trigger started one again five minutes later and the set was expired in the middle of the run (2026-12-23).
  foreach ($s in 'w32time', 'vmictimesync') { Set-Service $s -StartupType Disabled -ErrorAction SilentlyContinue; Stop-Service $s -Force -ErrorAction SilentlyContinue }
  Set-Date $wanted | Out-Null
  $clockFrom = [DateTime]::UtcNow; $clockRun = [Diagnostics.Stopwatch]::StartNew()
  $facts.clockSetTo = [DateTime]::UtcNow.ToString('s') + 'Z'
}
$facts | ConvertTo-Json | Set-Content "$out\sandbox.json" -Encoding UTF8
$ended = 'returned'
try { & (Join-Path $PSScriptRoot "$Scenario.ps1") }
catch {
  $ended = 'died'
  Add-Content "$out\report.txt" "FAIL  the scenario script died: $_ ($($_.InvocationInfo.PositionMessage -replace '\s+', ' '))" -Encoding UTF8
  $_ | Out-String | Write-Host -ForegroundColor Red
}
finally {
  if ($Clock) {
    $off = ([DateTime]::UtcNow - $clockFrom - $clockRun.Elapsed).TotalSeconds
    if ([math]::Abs($off) -gt 60) { Add-Content "$out\report.txt" "FAIL  the sandbox clock did not stay where it was set: it jumped by $([int]$off) s during the run, so the test manifests may have expired in the middle of it" -Encoding UTF8 }
  }
  Set-Content "$out\ended.txt" "$ended $(Get-Date -Format s) (UTC $([DateTime]::UtcNow.ToString('s'))Z)" -Encoding UTF8
}
