# Inside Windows Sandbox: product quality S-01 / MQ-03. The sandbox's own user runs every program with an administrator token (its desktop shell is elevated,
# as with User Account Control off or an unfiltered built-in Administrator), which is the state in which winget refuses Spotify's installer (0x8A150056).
# What it shows, without faking anything that cannot run:
#   0. the state of this Windows: EnableLUA, FilterAdministratorToken, this process's label, the desktop shell's token
#   1. winget present (App Installer and its dependencies are brought from Microsoft, as in discord-vencord)
#   2. the Apps card for Spotify and the PC setup preview of a profile that lists Spotify, read through UI Automation (screenshots beside the report)
#   3. mesura apps install --id spotify,telegram: preview, then --apply, with every winget process seen meanwhile and the elevation of its real token;
#      Spotify must be refused before winget starts, recorded as failed with the reason, and not installed; Telegram (a per-user package that does NOT refuse
#      administrator rights) must still install through the same path
#   4. the control: winget itself asked for Spotify here, to show the refusal Mesura avoids is real on this Windows
#   5. a standard (non-administrator) local user: the label of its token (the case where Mesura must NOT block)
. 'C:\Host\tools\sandbox\inside\common.ps1'
Say "== spotify-uac-off $(Get-Date -Format s) on $env:COMPUTERNAME as $env:USERNAME (admin: $(Is-Admin))"
$cli = Join-Path 'C:\Host\packages' $packages.cli
$appExe = Join-Path (Split-Path (Split-Path $cli)) 'Mesura.exe'
$work = 'C:\Host\out\s01'; New-Item -ItemType Directory -Force $work | Out-Null
function Mesura([string[]]$arguments, [int]$timeoutSec = 900) {
  $psi = New-Object Diagnostics.ProcessStartInfo $cli
  $psi.Arguments = (($arguments | ForEach-Object { if ($_ -match '[\s"]') { '"' + ($_ -replace '"', '\"') + '"' } else { $_ } }) -join ' ')
  $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true; $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
  $p = [Diagnostics.Process]::Start($psi)
  $o = $p.StandardOutput.ReadToEndAsync(); $e = $p.StandardError.ReadToEndAsync()
  if (-not $p.WaitForExit($timeoutSec * 1000)) { try { Stop-Process -Id $p.Id -Force } catch { }; return [pscustomobject]@{ Exit = -1; Text = 'TIMEOUT' } }
  [pscustomobject]@{ Exit = $p.ExitCode; Text = (($o.Result + "`n" + $e.Result).Trim()) }
}
$tokenCode = @'
using System; using System.Runtime.InteropServices;
public static class S01Token {
  [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
  [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int cls, out int info, int length, out int returned);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  // TokenElevation (20) of a process's primary token: "elevated", "not elevated", or why it could not be read.
  public static string Elevation(int pid) {
    var h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return "no access (" + Marshal.GetLastWin32Error() + ")";
    try { IntPtr t; if (!OpenProcessToken(h, 0x0008, out t)) return "no token (" + Marshal.GetLastWin32Error() + ")";
      try { int e, r; if (!GetTokenInformation(t, 20, out e, 4, out r)) return "unreadable"; return e != 0 ? "elevated" : "not elevated"; } finally { CloseHandle(t); } }
    finally { CloseHandle(h); }
  }
}
'@
Add-Type -TypeDefinition $tokenCode

# ---- 0. this Windows ----------------------------------------------------------------------------------------------------------------------------------------
$pol = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' -ErrorAction SilentlyContinue
Info '[0] EnableLUA' "$($pol.EnableLUA)"
Info '[0] FilterAdministratorToken' "$($pol.FilterAdministratorToken)"
Info '[0] this process' ((whoami /groups | Select-String 'Mandatory Label').Line -replace '\s+', ' ')
Info '[0] this account' ((whoami /user | Select-Object -Last 1) -replace '\s+', ' ')
$explorer = Get-Process explorer -ErrorAction SilentlyContinue | Select-Object -First 1
$shellElevation = if ($explorer) { [S01Token]::Elevation($explorer.Id) } else { 'no desktop shell' }
Check '[0] the desktop shell runs with an elevated token here (the S-01 condition)' ($shellElevation -eq 'elevated') $shellElevation

# ---- 1. winget ----------------------------------------------------------------------------------------------------------------------------------------------
$wingetExe = Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\winget.exe'
function Have-Winget { [bool](Get-Command winget -ErrorAction SilentlyContinue) -or (Test-Path $wingetExe) }
if (-not (Have-Winget)) {
  Info 'winget is not in this sandbox: installing App Installer with its dependencies from Microsoft'
  try {
    $dl = 'C:\s01-dl'; New-Item -ItemType Directory -Force $dl | Out-Null
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest 'https://github.com/microsoft/winget-cli/releases/latest/download/DesktopAppInstaller_Dependencies.zip' -OutFile "$dl\deps.zip" -UseBasicParsing
    Expand-Archive "$dl\deps.zip" "$dl\deps" -Force
    Invoke-WebRequest 'https://github.com/microsoft/winget-cli/releases/latest/download/Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle' -OutFile "$dl\winget.msixbundle" -UseBasicParsing
    foreach ($f in (Get-ChildItem "$dl\deps" -Recurse -Filter '*.appx' | Where-Object { $_.FullName -match '\\x64\\' })) { try { Add-AppxPackage $f.FullName } catch { Info "dependency $($f.Name) not added" $_.Exception.Message.Split("`n")[0] } }
    Add-AppxPackage "$dl\winget.msixbundle"
    $env:PATH += ";$(Split-Path $wingetExe)"
  } catch { Info 'bringing winget failed' $_.Exception.Message }
}
$ErrorActionPreference = 'Continue'
$wv = if (Have-Winget) { (& winget --version 2>&1 | Out-String).Trim() } else { '' }
Check '[1] winget runs in the sandbox' ($wv -match '^v\d') $wv
if ($wv -notmatch '^v\d') { Info 'Without winget the install path cannot be tested here: stopping.'; Say "== done $(Get-Date -Format s)"; return }
$null = & winget source update 2>&1
function Listed([string]$id) { $null = & winget list --exact --id $id --accept-source-agreements --disable-interactivity 2>&1; $LASTEXITCODE -eq 0 }
Check '[1] Spotify is not installed before the test' (-not (Listed 'Spotify.Spotify'))
Check '[1] Telegram is not installed before the test' (-not (Listed 'Telegram.TelegramDesktop'))

# ---- 2. the window: the Apps card and a PC setup preview ----------------------------------------------------------------------------------------------------
$profilePath = Join-Path $env:USERPROFILE 'Documents\s01-check.profile.json'
New-Item -ItemType Directory -Force (Split-Path $profilePath) | Out-Null
'{ "kind": "Mesura.SetupProfile", "schemaVersion": 1, "name": "S-01 check", "description": "Spotify and Telegram.", "bundles": [], "apps": [ "spotify", "telegram" ], "configApps": [], "windowsPresets": [], "windows": [] }' | Set-Content $profilePath -Encoding utf8
$settingsFile = Join-Path $env:LOCALAPPDATA 'Mesura\Setup\app-settings.json'
New-Item -ItemType Directory -Force (Split-Path $settingsFile) | Out-Null
$seed = [ordered]@{ Language = 'en'; StartupMode = 'normal'; CheckForUpdates = $false
  RecentProfiles = @([ordered]@{ Path = $profilePath; Name = 'S-01 check'; LastUsedUtc = '2026-12-17T12:00:00.000Z'; Action = 'Opened'; Apps = @('spotify', 'telegram') }) }
$seed | ConvertTo-Json -Depth 6 | Set-Content $settingsFile -Encoding utf8
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class S01Win { [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
  [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hgt, bool repaint); }
'@
$A = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]
$cardTexts = @(); $cardCheckEnabled = $null; $previewLines = @()
if (Test-Path $appExe) {
  $proc = Start-Process $appExe -ArgumentList '--no-elevate' -PassThru
  $dl = (Get-Date).AddSeconds(60); while ($proc.MainWindowHandle -eq 0 -and (Get-Date) -lt $dl) { Start-Sleep -Milliseconds 400; $proc.Refresh() }
  $h = $proc.MainWindowHandle
  Info '[2] Mesura process' "elevation $([S01Token]::Elevation($proc.Id))"
  if ($h -ne 0) {
    [S01Win]::MoveWindow($h, 20, 20, 1280, 860, $true) | Out-Null
    Start-Sleep -Seconds 6
    $root = $A::FromHandle($h)
    function Named([string]$name, $type = $null) { $c = New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name); @($root.FindAll($TS::Descendants, $c)) | Where-Object { -not $type -or $_.Current.ControlType -eq $type } | Select-Object -First 1 }
    function Shot([string]$file) {
      $r = New-Object S01Win+RECT; [S01Win]::GetWindowRect($h, [ref]$r) | Out-Null
      $bmp = New-Object System.Drawing.Bitmap ($r.Right - $r.Left), ($r.Bottom - $r.Top)
      $g = [System.Drawing.Graphics]::FromImage($bmp); $hdc = $g.GetHdc(); [S01Win]::PrintWindow($h, $hdc, 2) | Out-Null; $g.ReleaseHdc($hdc); $g.Dispose()
      $bmp.Save($file, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    }
    function Texts($scope) { @($scope.FindAll($TS::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) | ForEach-Object { $_.Current.Name } | Where-Object { $_ } }
    $walker = [System.Windows.Automation.TreeWalker]::RawViewWalker
    $boxCond = New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::CheckBox)
    # An app card: the nearest ancestor of the app's name text that also holds a check box.
    function Card([string]$name) {
      $t = Named $name $CT::Text; if (-not $t) { return $null }
      $e = $t
      for ($k = 0; $k -lt 8 -and $e; $k++) { $e = $walker.GetParent($e); if ($e -and $e.FindFirst($TS::Descendants, $boxCond)) { return $e } }
      $null
    }
    # Apps
    $nav = Named 'Apps' $CT::RadioButton
    if ($nav) { $nav.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
    # detection asks winget about every app: wait until the Spotify card has left "Checking"
    $card = $null
    for ($t = 0; $t -lt 120; $t++) {
      $card = Card 'Spotify'
      if ($card) { $cardTexts = @(Texts $card); if ($cardTexts -match '^Install (by hand|manually)$' -or $cardTexts -contains 'Not installed' -or $cardTexts -contains 'Installed') { break } }
      Start-Sleep -Seconds 1
    }
    if ($card) {
      $box = @($card.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, $CT::CheckBox)))) | Select-Object -First 1
      $cardCheckEnabled = if ($box) { $box.Current.IsEnabled } else { $null }
      $help = @(@($card.FindAll($TS::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) + @($card) | ForEach-Object { $_.Current.HelpText } | Where-Object { $_ })
      $cardTexts += $help
      try { $card.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView() } catch { }
    }
    Start-Sleep -Milliseconds 700; Shot "$work\apps-card.png"
    # The reason is the state pill's tooltip: hover it and capture the screen (a tooltip is a window of its own, so not in PrintWindow's picture).
    $pill = Named 'Install by hand' $CT::Text; if (-not $pill) { $pill = Named 'Install manually' $CT::Text }   # the label since 2026-12-23
    if ($pill) {
      $r = $pill.Current.BoundingRectangle
      [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point ([int]($r.X + $r.Width / 2)), ([int]($r.Y + $r.Height / 2)); Start-Sleep -Milliseconds 150
      [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point ([int]($r.X + $r.Width / 2 + 3)), ([int]($r.Y + $r.Height / 2 + 2)); Start-Sleep -Seconds 2
      $wr = New-Object S01Win+RECT; [S01Win]::GetWindowRect($h, [ref]$wr) | Out-Null
      $bmp = New-Object System.Drawing.Bitmap ($wr.Right - $wr.Left), ($wr.Bottom - $wr.Top); $g = [System.Drawing.Graphics]::FromImage($bmp)
      $g.CopyFromScreen($wr.Left, $wr.Top, 0, 0, $bmp.Size); $g.Dispose(); $bmp.Save("$work\apps-card-tooltip.png", [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
      Info '[2] the pill''s reason for keyboard and screen readers (HelpText)' $pill.Current.HelpText
      [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point 5, 5
    }
    Info '[2] the Spotify card reads' (($cardTexts | Select-Object -Unique) -join ' | ')
    Check '[2] the Spotify card says "Install manually" ("Install by hand" up to 1.1.0-preview.1)' ([bool]($cardTexts -match '^Install (by hand|manually)$'))
    Check '[2] the card gives the reason (administrator rights, User Account Control)' ([bool]($cardTexts | Where-Object { $_ -match 'refuses administrator rights' }))
    Check '[2] Spotify cannot be ticked' ($cardCheckEnabled -eq $false) "checkbox enabled: $cardCheckEnabled"
    $tg = Card 'Telegram'
    if ($tg) { Info '[2] the Telegram card reads (allowed package, same per-user path)' ((Texts $tg | Select-Object -Unique) -join ' | ') }
    # PC setup preview of the profile that lists Spotify (opening it only reads it)
    $more = @($root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, 'More')))) | Where-Object { $_.GetCurrentPropertyValue($A::IsTogglePatternAvailableProperty) } | Select-Object -First 1
    if ($more) { $more.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -Milliseconds 600 }
    $nav = Named 'Backups' $CT::RadioButton
    if (-not $nav) { $nav = @($A::RootElement.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, 'Backups')))) | Where-Object { $_.Current.ControlType -eq $CT::RadioButton } | Select-Object -First 1 }
    if ($nav) { $nav.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Seconds 1 }
    $tab = Named 'PC setup'; if ($tab) { $tab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Seconds 1 }
    $open = Named 'Open' $CT::Button
    if ($open) { $open.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    for ($t = 0; $t -lt 60; $t++) { if (Named '1 to install') { break }; Start-Sleep -Seconds 1 }
    # The app step's lines are folded: open them (Details), which only shows text
    # the chevron of step 1 is named "<step>, Details" ("Apps, Details")
    $details = @($root.FindAll($TS::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) | Where-Object { $_.Current.Name -eq 'Apps, Details' -or ($_.Current.Name -like '*Details' -and $_.GetCurrentPropertyValue($A::IsTogglePatternAvailableProperty)) } | Select-Object -First 1
    if ($details) { try { $details.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() } catch { Info '[2] Details could not be opened' $_.Exception.Message }; Start-Sleep -Seconds 1 }
    for ($t = 0; $t -lt 30; $t++) { $previewLines = @(Texts $root | Where-Object { $_ -match '^(Spotify|Telegram)' }); if ($previewLines | Where-Object { $_ -match '^Spotify: ' }) { break }; Start-Sleep -Seconds 1 }
    Texts $root | Set-Content "$work\backups-page-texts.txt" -Encoding utf8
    $sc = New-Object System.Windows.Automation.PropertyCondition($A::IsScrollPatternAvailableProperty, $true)
    $viewer = @($root.FindAll($TS::Descendants, $sc)) | Where-Object { -not $_.Current.IsOffscreen -and $_.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern).Current.VerticallyScrollable -and $_.Current.BoundingRectangle.Width -gt 600 } | Select-Object -First 1
    if ($viewer) { $viewer.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern).SetScrollPercent(-1, 100); Start-Sleep -Milliseconds 900 }
    Start-Sleep -Milliseconds 700; Shot "$work\profile-preview.png"
    Info '[2] the PC setup preview reads' (($previewLines | Select-Object -Unique) -join ' | ')
    Check '[2] the preview says Spotify is installed by hand, with the same reason' ([bool]($previewLines | Where-Object { $_ -match '^Spotify: install (by hand|manually) .*refuses administrator rights' }))
    Check '[2] the preview still plans Telegram' ([bool]($previewLines | Where-Object { $_ -match '^Telegram' }))
  } else { Check '[2] the window opened' $false }
  Start-Process $appExe -ArgumentList '--exit' -Wait
  Start-Sleep -Seconds 3; Get-Process Mesura -ErrorAction SilentlyContinue | Stop-Process -Force
} else { Check '[2] the app is in the packages folder' $false $appExe }

# ---- 3. the command line: preview, then --apply, watching every winget process ------------------------------------------------------------------------------
$pre = Mesura @('apps', 'install', '--id', 'spotify,telegram')
Info '[3] preview' (($pre.Text -split "`r?`n" | Where-Object { $_ -match 'Spotify|Telegram|refuses' }) -join ' / ')
Check '[3] the command-line preview says Spotify is not run here, with the reason' ($pre.Text -match 'by hand \(not run here\)\s+Spotify' -and $pre.Text -match 'refuses to run with administrator rights')
Check '[3] the command-line preview still plans Telegram' ($pre.Text -match '(?m)^\s+install\s+Telegram')
$stop = "$work\watch.stop"; $seen = "$work\winget-processes.txt"; Remove-Item $stop, $seen -ErrorAction SilentlyContinue
$watch = Start-Job -ArgumentList $tokenCode, $stop, $seen -ScriptBlock {
  param($code, $stop, $seen)
  Add-Type -TypeDefinition $code
  $known = @{}
  while (-not (Test-Path $stop)) {
    foreach ($p in @(Get-CimInstance Win32_Process -Filter "Name='winget.exe' OR Name='WindowsPackageManagerServer.exe' OR Name LIKE '%Spotify%' OR Name LIKE 'tsetup%'" -ErrorAction SilentlyContinue)) {
      if (-not $known.ContainsKey($p.ProcessId)) { $known[$p.ProcessId] = 1; Add-Content $seen ("{0} | {1} | token {2} | {3}" -f $p.ProcessId, $p.Name, [S01Token]::Elevation([int]$p.ProcessId), $p.CommandLine) }
    }
    Start-Sleep -Milliseconds 150
  }
}
Start-Sleep -Seconds 3
$run = Mesura @('apps', 'install', '--id', 'spotify,telegram', '--apply') 1200
Start-Sleep -Seconds 2; New-Item -ItemType File $stop | Out-Null; Wait-Job $watch -Timeout 30 | Out-Null; Remove-Job $watch -Force
$run.Text | Set-Content "$work\apply-output.txt" -Encoding utf8
$procs = if (Test-Path $seen) { @(Get-Content $seen) } else { @() }
foreach ($l in $procs) { Info '[3] seen' $l }
Info '[3] exit code' "$($run.Exit)"
Check '[3] the result names the reason before anything started' ($run.Text -match 'Nothing was started') (($run.Text -split "`r?`n" | Where-Object { $_ -match 'Spotify' }) -join ' / ')
Check '[3] no winget process was asked to install Spotify' (-not ($procs | Where-Object { $_ -match 'install' -and $_ -match 'Spotify\.Spotify' }))
Check '[3] winget was asked to install Telegram (allowed package, same path)' ([bool]($procs | Where-Object { $_ -match 'install' -and $_ -match 'Telegram\.TelegramDesktop' }))
$tgProc = $procs | Where-Object { $_ -match 'install' -and $_ -match 'Telegram\.TelegramDesktop' } | Select-Object -First 1
if ($tgProc) { Info '[3] the token winget really had for Telegram' (($tgProc -split '\|')[2].Trim()) }
$recordDir = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Mesura\Setup\history') -Directory -Filter '*apps-install*' -ErrorAction SilentlyContinue | Sort-Object Name | Select-Object -Last 1
$record = if ($recordDir) { Join-Path $recordDir.FullName 'run.json' } else { $null }
if ($record -and (Test-Path $record)) {
  Copy-Item $record "$work\history-record.json"
  $j = Get-Content -Raw $record | ConvertFrom-Json
  foreach ($a in @($j.apps)) { Info '[3] recorded' ("{0}: {1} - {2}" -f $a.appId, $a.status, $a.detail) }
  $sp = @($j.apps) | Where-Object { $_.appId -eq 'spotify' } | Select-Object -First 1
  $spStatus = "$($sp.status)"
  Check '[3] Spotify is recorded as not installed (never as success)' ($spStatus -and $spStatus -notmatch '^(?i)(succeeded|succeededrebootrequired|alreadyinstalled)$') $spStatus
  $tgStatus = "$((@($j.apps) | Where-Object { $_.appId -eq 'telegram' } | Select-Object -First 1).status)"
  Info '[3] Telegram recorded as' $tgStatus
} else { Check '[3] a history record was written' $false }
Check '[3] Spotify is not installed after the run' (-not (Listed 'Spotify.Spotify'))
Check '[3] Telegram is installed after the run' (Listed 'Telegram.TelegramDesktop')

# ---- 4. the control: winget itself, asked for Spotify on this Windows ---------------------------------------------------------------------------------------
$out4 = & winget install --exact --id Spotify.Spotify --source winget --silent --accept-package-agreements --accept-source-agreements --disable-interactivity 2>&1 | Out-String
$code4 = $LASTEXITCODE
Info '[4] winget install Spotify.Spotify, exit' ('0x{0:X8}' -f $code4)
Info '[4] winget says' (($out4 -split "`r?`n" | Where-Object { $_ -match '\S' } | Select-Object -Last 3) -join ' / ')
Check '[4] winget refuses Spotify here with 0x8A150056 (the failure Mesura now says before starting)' (('0x{0:X8}' -f $code4) -eq '0x8A150056')
Check '[4] Spotify is still not installed' (-not (Listed 'Spotify.Spotify'))

# ---- 5. a standard user: what token its programs get ----------------------------------------------------------------------------------------------------------
try {
  $chars = [char[]]'abcdefghjkmnpqrstuvwxyzABCDEFGHJKMNPQRSTUVWXYZ23456789!#%'
  $pw = -join (1..20 | ForEach-Object { $chars | Get-Random })   # made here, used once, never written down; the sandbox is thrown away
  $sec = ConvertTo-SecureString $pw -AsPlainText -Force
  New-LocalUser -Name 's01std' -Password $sec -AccountNeverExpires -ErrorAction Stop | Out-Null
  $cred = New-Object Management.Automation.PSCredential ("$env:COMPUTERNAME\s01std", $sec)
  $o5 = "$work\std-label.txt"; Remove-Item $o5 -ErrorAction SilentlyContinue
  $p5 = Start-Process cmd.exe -ArgumentList "/c whoami /groups > `"$o5`" 2>&1" -Credential $cred -WorkingDirectory 'C:\' -Wait -PassThru -LoadUserProfile
  $label = if (Test-Path $o5) { (Get-Content $o5 | Select-String 'Mandatory Label').Line -replace '\s+', ' ' } else { '' }
  Info '[5] a standard user''s program' $label
  Check '[5] a standard user''s programs are not elevated here (Mesura must not block Spotify for them)' ($label -match 'Medium Mandatory Level')
  Info '[5] not tested' 'installing Spotify as that user: App Installer (winget) is registered only for the sandbox user, so winget cannot run for a second account here'
} catch { Info '[5] the standard user could not be made' $_.Exception.Message }
Say "== done $(Get-Date -Format s)"
