# Inside Windows Sandbox: a setting somebody asked Mesura for that already held the wanted value. Two runs, two disposable Windows; what is set is read with PowerShell, never with Mesura.
#   first run          AutoPlay off and Windows Search disabled are set here without Mesura and then asked for in Mesura; the advertising ID is off too, and nobody asks for it. The setup is saved.
#   second run, -Carry results\carry of the first one: a Windows where none of the three is so. The setup is restored and undone.
# Lines that start with INFO [known limit] say what this build does where the choice isn't kept in full; they are no pass.
# Packages: packages.json (cli = Mesura\cli\mesura.exe).
. 'C:\Host\tools\sandbox\inside\common.ps1'
$ErrorActionPreference = 'Continue'
$restoring = Test-Path 'C:\Host\carry\asked.profile.json'
Say "== already-set, $(if ($restoring) { 'the second Windows: restore' } else { 'the first Windows: save' }) $(Get-Date -Format s) on $([Environment]::OSVersion.Version) (admin: $(Is-Admin))"
$cli = Join-Path 'C:\Host\packages' $packages.cli
Info "this build: $((Get-Item $cli).VersionInfo.ProductVersion)" (Get-FileHash $cli).Hash
$history = Join-Path $data 'Setup\history'
$autoplay = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\AutoplayHandlers'; $advertising = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo'
$advanced = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced'; $search = 'HKLM:\SYSTEM\CurrentControlSet\Services\WSearch'
function Value([string]$key, [string]$name) { $v = (Get-ItemProperty $key -Name $name -ErrorAction SilentlyContinue).$name; if ($null -eq $v) { 'not set' } else { "$v" } }
function Put([string]$key, [string]$name, [int]$value) { if (-not (Test-Path $key)) { New-Item -Force $key | Out-Null }; Set-ItemProperty $key -Name $name -Value $value -Type DWord }
function State { "AutoPlay off $(Value $autoplay 'DisableAutoplay'), search start $(Value $search 'Start'), advertising $(Value $advertising 'Enabled'), HideFileExt $(Value $advanced 'HideFileExt')" }
function Records { @(Get-ChildItem $history -Recurse -Filter 'run.json' -ErrorAction SilentlyContinue | Sort-Object { $_.Directory.Name }) }
$script:n = 0
function Mesura([string]$what, [string[]]$arguments) {
  $script:n++; $text = RunCli $cli $arguments; $script:exit = $LASTEXITCODE
  "> $($arguments -join ' ')`r`n$text`r`nexit $script:exit" | Set-Content ("C:\Host\out\{0:00}-$what.txt" -f $script:n) -Encoding UTF8
  $text
}
function Saved([string]$file) { if (Test-Path $file) { @((Get-Content -Raw -Encoding UTF8 $file | ConvertFrom-Json).windows | Where-Object { $_ } | Sort-Object) } else { @() } }
function Same($a, $b) { (@($a) -join '|') -eq (@($b) -join '|') }

if (-not $restoring) {
  $carry = 'C:\Host\out\carry'; New-Item -ItemType Directory -Force $carry | Out-Null
  Put $autoplay 'DisableAutoplay' 1; Put $advertising 'Enabled' 0; Put $advanced 'HideFileExt' 1; Set-ItemProperty $search -Name Start -Value 4
  $before = State; Info 'set without Mesura' $before
  $text = Mesura 'ask-alone' @('windows', 'apply', '--id', 'explorer.autoplay-off,services.windows-search-off', '--apply', '--no-restore-point')
  Check '[alone] asking for what is already so changes nothing and is no error' ($script:exit -eq 0 -and (State) -eq $before) (State)
  $null = Mesura 'save-alone' @('profile', 'save', '--out', 'C:\alone.profile.json')
  Info '[known limit] asked for alone, nothing changed' "$((Records).Count) records in the history, saved: $((Saved 'C:\alone.profile.json') -join ', ')"

  $text = Mesura 'ask-with-another' @('windows', 'apply', '--id', 'explorer.autoplay-off,services.windows-search-off,explorer.show-extensions', '--apply', '--no-restore-point')
  $run = if ($text -match 'history run ([0-9A-Za-z-]+)') { $Matches[1] } else { '' }
  Check '[together] the run is recorded, with the two settings as already applied' ($run -and @((Get-Content -Raw -Encoding UTF8 (Records)[-1].FullName | ConvertFrom-Json).windows | Where-Object { $_.status -eq 'AlreadyApplied' }).Count -eq 2)
  $null = Mesura 'save' @('profile', 'save', '--out', "$carry\asked.profile.json")
  $saved = Saved "$carry\asked.profile.json"
  Check '[together] the file holds the three settings that were asked for and not the advertising ID' (Same $saved @('explorer.autoplay-off', 'explorer.show-extensions', 'services.windows-search-off')) ($saved -join ', ')

  $null = Mesura 'undo' @('windows', 'revert', '--run', $run, '--apply')
  Check '[undo] what Mesura wrote is back, and what it only found is as it was' ((State) -eq $before) (State)
  $null = Mesura 'save-after-undo' @('profile', 'save', '--out', 'C:\after-undo.profile.json')
  Info '[known limit] saved after that run was undone' ((Saved 'C:\after-undo.profile.json') -join ', ')
  Say "== done $(Get-Date -Format s)"; return
}

Remove-ItemProperty $autoplay -Name DisableAutoplay -ErrorAction SilentlyContinue; Put $advertising 'Enabled' 1; Put $advanced 'HideFileExt' 1; Set-ItemProperty $search -Name Start -Value 2
$before = State; Info 'the second Windows, before' $before
$file = 'C:\asked.profile.json'; Copy-Item 'C:\Host\carry\asked.profile.json' $file
$null = Mesura 'preview' @('profile', 'run', '--in', $file)
Check '[restore] the preview changes nothing' ((State) -eq $before -and (Records).Count -eq 0)
$null = Mesura 'restore' @('profile', 'run', '--in', $file, '--apply')
Check '[restore] the settings that were already set on the first PC are set here' ((Value $autoplay 'DisableAutoplay') -eq '1' -and (Value $search 'Start') -eq '4' -and (Value $advanced 'HideFileExt') -eq '0') (State)
Check '[restore] the advertising ID, which nobody asked for, is as it was' ((Value $advertising 'Enabled') -eq '1') (State)
$null = Mesura 'undo' @('windows', 'revert', '--run', (Records)[-1].Directory.Name, '--apply')
Check '[undo] every value is as it was before the restore' ((State) -eq $before) (State)
Say "== done $(Get-Date -Format s)"
