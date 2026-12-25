# Inside Windows Sandbox: a PC setup saved on one Windows and brought back on another, which is what Backups promises. Two runs, two disposable Windows:
#   first run          this Windows is set up through Mesura (two apps, Mesura Reference and two more settings, the settings files of four apps) and saved: results\carry holds the two files of the
#                      PC setup and what Windows' own tools read here (state.json);
#   second run, -Carry results\carry of the first one: a fresh Windows opens the setup (preview), runs it, runs it again once the apps have made their settings files, is compared with the
#                      first Windows value by value, says there is nothing left to do, and is undone back to what it was.
# The apps are really installed with winget. Discord, Vencord, Brave and Spotify are NOT installed: their settings files are written by hand in the shape the real ones have.
# A file break-on-purpose.txt beside the packages changes the carried setup and leaves out the Undo: the second run must then be full of FAIL, or its PASS means nothing.
# Packages: as for catalog-ops, with Mesura.exe one folder above the cli.
. 'C:\Host\tools\sandbox\inside\common.ps1'
. 'C:\Host\tools\sandbox\inside\catalog-read.ps1'
$restoring = Test-Path 'C:\Host\carry\state.json'
Say "== backup-roundtrip, $(if ($restoring) { 'the second Windows: restore' } else { 'the first Windows: save' }) $(Get-Date -Format s) on $([Environment]::OSVersion.Version) (admin: $(Is-Admin))"
$cli = Join-Path 'C:\Host\packages' $packages.cli; $appExe = Join-Path (Split-Path (Split-Path $cli)) 'Mesura.exe'
Info "mesura $((Get-Item $cli).VersionInfo.ProductVersion)" (Get-FileHash $cli).Hash
$history = Join-Path $data 'Setup\history'; $utf8 = New-Object Text.UTF8Encoding $false
function Records { @(Get-ChildItem $history -Recurse -Filter 'run.json' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime) }

$ProgressPreference = 'SilentlyContinue'; [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$env:PATH += ';' + (Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps')
if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
  $dl = 'C:\wg'; New-Item -ItemType Directory -Force $dl | Out-Null
  try {
    Invoke-WebRequest 'https://github.com/microsoft/winget-cli/releases/latest/download/DesktopAppInstaller_Dependencies.zip' -OutFile "$dl\deps.zip" -UseBasicParsing
    Expand-Archive "$dl\deps.zip" "$dl\deps" -Force
    Invoke-WebRequest 'https://github.com/microsoft/winget-cli/releases/latest/download/Microsoft.DesktopAppInstaller_8wekyb3d8bbwe.msixbundle' -OutFile "$dl\winget.msixbundle" -UseBasicParsing
    foreach ($f in (Get-ChildItem "$dl\deps" -Recurse -Filter '*.appx' | Where-Object { $_.FullName -match '\\x64\\' })) { try { Add-AppxPackage $f.FullName } catch { } }
    Add-AppxPackage "$dl\winget.msixbundle"; Start-Sleep 5
  } catch { Info 'bringing winget failed' $_.Exception.Message }
}
$wv = if (Get-Command winget -ErrorAction SilentlyContinue) { (& winget --version 2>&1 | Out-String).Trim() } else { '' }
Check 'winget runs in the sandbox' ($wv -match '^v\d') $wv
if ($wv -notmatch '^v\d') { Say "== done $(Get-Date -Format s)"; return }
$old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'; $null = & winget source update 2>&1; $ErrorActionPreference = $old
function In-Winget([string]$id) { (RunCli 'winget' @('list', '--exact', '--id', $id, '--accept-source-agreements')) -match [regex]::Escape($id) }

# The four apps' settings files. "mine" is the owner's PC, "fresh" is what the apps write at their first start on the new one; both hold things that must never travel.
$files = [ordered]@{
  discord = Join-Path $env:APPDATA 'discord\settings.json'; vencord = Join-Path $env:APPDATA 'Vencord\settings\settings.json'
  brave = Join-Path $env:LOCALAPPDATA 'BraveSoftware\Brave-Browser\User Data\Default\Preferences'; spotify = Join-Path $env:APPDATA 'Spotify\prefs'
}
$mine = @{
  discord = '{ "BACKGROUND_COLOR": "#123456", "MINIMIZE_TO_TRAY": false, "audioSubsystem": "legacy", "IS_MAXIMIZED": true, "WINDOW_BOUNDS": { "x": 11, "y": 22, "width": 1111, "height": 777 } }'
  vencord = '{ "autoUpdate": false, "useQuickCss": false, "frameless": true, "enabledThemes": [ "mine.css" ], "cloud": { "authenticated": true, "url": "https://cloud.invalid/SECRET-ONE" }, "plugins": { "Translate": { "enabled": true, "deeplApiKey": "SECRET-TWO", "autoTranslate": true }, "NoTrack": { "enabled": true } } }'
  brave = '{ "brave": { "new_tab_page": { "show_clock": true, "show_stats": false }, "wallet": { "show_wallet_icon_on_toolbar": false }, "enable_closing_last_tab": false }, "browser": { "enable_spellchecking": false, "window_placement": { "left": 33 } }, "intl": { "accept_languages": "ru,en-US,en" }, "account_info": [ { "email": "SECRET-THREE" } ] }'
  spotify = "language=`"ru`"`napp.autostart-mode=`"off`"`nautologin.username=`"SECRET-FOUR`"`nstorage.last-location=`"D:\\SECRET-FIVE`"`n"
}
$fresh = @{
  discord = '{ "BACKGROUND_COLOR": "#ffffff", "MINIMIZE_TO_TRAY": true, "IS_MAXIMIZED": false, "WINDOW_BOUNDS": { "x": 0, "y": 0, "width": 940, "height": 500 } }'
  vencord = '{ "autoUpdate": true, "useQuickCss": true, "frameless": false, "enabledThemes": [], "cloud": { "authenticated": false, "url": "https://cloud.invalid/new-pc" }, "plugins": { "Translate": { "enabled": false, "deeplApiKey": "KEY-OF-THE-NEW-PC" }, "NoTrack": { "enabled": false } } }'
  brave = '{ "brave": { "new_tab_page": { "show_clock": false, "show_stats": true }, "wallet": { "show_wallet_icon_on_toolbar": true }, "enable_closing_last_tab": true }, "browser": { "enable_spellchecking": true, "window_placement": { "left": 0 } }, "intl": { "accept_languages": "en-US,en" }, "account_info": [ { "email": "new-pc" } ] }'
  spotify = "language=`"en`"`napp.autostart-mode=`"on`"`nautologin.username=`"new-pc`"`nstorage.last-location=`"C:\\new-pc`"`n"
}
function Write-Settings($set) { foreach ($a in $files.Keys) { New-Item -ItemType Directory -Force (Split-Path $files[$a]) | Out-Null; [IO.File]::WriteAllText($files[$a], $set[$a], $utf8) } }
# What must be the same on both PCs, and what must stay each PC's own, read from the files without Mesura.
function Read-Settings {
  $d = Get-Content -Raw $files.discord | ConvertFrom-Json; $v = Get-Content -Raw $files.vencord | ConvertFrom-Json; $b = Get-Content -Raw $files.brave | ConvertFrom-Json; $s = Get-Content -Raw $files.spotify
  [pscustomobject]@{
    Travels = @("discord $($d.BACKGROUND_COLOR) $($d.MINIMIZE_TO_TRAY) $($d.audioSubsystem)", "vencord $($v.autoUpdate) $($v.useQuickCss) $($v.frameless) $($v.enabledThemes -join ',') $($v.plugins.Translate.enabled) $($v.plugins.Translate.autoTranslate) $($v.plugins.NoTrack.enabled)",
      "brave $($b.brave.new_tab_page.show_clock) $($b.brave.new_tab_page.show_stats) $($b.brave.wallet.show_wallet_icon_on_toolbar) $($b.brave.enable_closing_last_tab) $($b.browser.enable_spellchecking) $($b.intl.accept_languages)",
      "spotify $([regex]::Match($s, '(?m)^language=.*$').Value.Trim()) $([regex]::Match($s, '(?m)^app\.autostart-mode=.*$').Value.Trim())")
    Stays = @("discord $($d.IS_MAXIMIZED) $($d.WINDOW_BOUNDS.width)", "vencord $($v.cloud.authenticated) $($v.cloud.url) $($v.plugins.Translate.deeplApiKey)", "brave $($b.browser.window_placement.left) $($b.account_info[0].email)",
      "spotify $([regex]::Match($s, '(?m)^autologin\.username=.*$').Value.Trim()) $([regex]::Match($s, '(?m)^storage\.last-location=.*$').Value.Trim())")
  }
}
# Everything the given entries write, as Windows' own tools read it: one line per value.
function Read-System($ids) {
  $lines = [ordered]@{}
  foreach ($id in $ids) {
    $op = $catalog | Where-Object { $_.id -eq $id } | Select-Object -First 1
    foreach ($t in @(Targets $op)) { $lines["$id | $($t.Hive)\$($t.Path)\$($t.Name)"] = Read-Value $t }
    $other = Read-Other $op; if ($other) { $lines["$id | services, tasks, plan"] = $other }
  }
  $lines["active plan's name"] = [regex]::Match((powercfg.exe /getactivescheme | Out-String), '\((.*)\)').Groups[1].Value
  $lines
}
function Unlike($wanted, $actual) { @(foreach ($k in $wanted.Keys) { if ($wanted[$k] -ne $actual[$k]) { "$k`: wanted '$($wanted[$k])', is '$($actual[$k])'" } }) }

if (-not $restoring) {
  $carry = 'C:\Host\out\carry'; New-Item -ItemType Directory -Force $carry | Out-Null
  $text = RunCli $cli @('apps', 'install', '--id', 'notepadpp,sevenzip', '--apply')
  Check '[save] the two apps are installed' ((In-Winget 'Notepad++.Notepad++') -and (In-Winget '7zip.7zip')) (($text -split "`n")[-1])
  Write-Settings $mine
  $text = RunCli $cli @('windows', 'apply', '--profile', 'recommended-gaming', '--apply', '--no-restore-point'); $text | Set-Content 'C:\Host\out\apply-reference.txt' -Encoding UTF8
  $text = RunCli $cli @('windows', 'apply', '--id', 'explorer.autoplay-off,explorer.show-extensions', '--apply', '--no-restore-point'); $text | Set-Content 'C:\Host\out\apply-two.txt' -Encoding UTF8
  $changed = @(Records | ForEach-Object { (Get-Content -Raw -Encoding UTF8 $_.FullName | ConvertFrom-Json).windows } | Where-Object { $_ -and $_.status -match 'Applied|Restart' -and @($_.changes).Count -gt 0 } | ForEach-Object { $_.operationId } | Sort-Object -Unique)
  Check '[save] Mesura changed settings on this Windows' ($changed.Count -gt 5) "$($changed.Count): $($changed -join ', ')"

  $text = RunCli $cli @('profile', 'save', '--out', "$carry\my-pc.profile.json"); $text | Set-Content 'C:\Host\out\save.txt' -Encoding UTF8
  Check '[save] a PC setup and its settings file are written' ((Test-Path "$carry\my-pc.profile.json") -and (Test-Path "$carry\my-pc.settings.json")) (($text -split "`r?`n") -join ' | ')
  $setup = Get-Content -Raw -Encoding UTF8 "$carry\my-pc.profile.json" | ConvertFrom-Json
  Check '[save] it names both apps' ((@($setup.apps) -contains 'notepadpp') -and (@($setup.apps) -contains 'sevenzip')) ($setup.apps -join ', ')
  $missing = @($changed | Where-Object { @($setup.windows) -notcontains $_ })
  Check '[save] it names every setting Mesura changed here' ($missing.Count -eq 0) "missing: $($missing -join ', ')"
  $both = (Get-Content -Raw "$carry\my-pc.profile.json") + (Get-Content -Raw "$carry\my-pc.settings.json")
  Check '[save] no secret, session, path or user name is in the two files' ($both -notmatch 'SECRET|WDAGUtilityAccount|[A-Za-z]:\\\\') ([regex]::Matches($both, 'SECRET-\w+|WDAGUtilityAccount|[A-Za-z]:\\\\[^"]*') -join ', ')
  # An entry that only happens to be so here (an app that was never installed, a service as Windows ships it) must not travel: it would remove apps from the other PC that nobody chose to remove.
  $asked = @(Records | ForEach-Object { (Get-Content -Raw -Encoding UTF8 $_.FullName | ConvertFrom-Json).windows } | Where-Object { $_ -and $_.status -match 'Applied' } | ForEach-Object { $_.operationId })
  $stray = @($setup.windows | Where-Object { $id = $_; $asked -notcontains $id -and ($catalog | Where-Object { $_.id -eq $id } | Where-Object { -not $_.registry -or $_.appx -or $_.services -or $_.features -or $_.tasks -or $_.powerSettings }) })
  Check '[save] nothing is saved that was never chosen here and only happens to be so' ($stray.Count -eq 0) ($stray -join ', ')
  Check '[save] this PC has no NVIDIA card, so no NVIDIA configuration is saved' (-not $setup.nvidia)
  [ordered]@{ ids = @($setup.windows); system = (Read-System $setup.windows); travels = (Read-Settings).Travels } | ConvertTo-Json -Depth 5 | Set-Content "$carry\state.json" -Encoding UTF8
  Info '[save] values kept for the comparison' "$((Read-System $setup.windows).Count) of $(@($setup.windows).Count) settings"
  Say "== done $(Get-Date -Format s)"; return
}

# ---- the second Windows -----------------------------------------------------------------------------------------------------------------------------------------------------
$broken = Test-Path 'C:\Host\packages\break-on-purpose.txt'
$setupFolder = 'C:\setup'; Copy-Item 'C:\Host\carry' $setupFolder -Recurse; $setupFile = "$setupFolder\my-pc.profile.json"
$first = Get-Content -Raw -Encoding UTF8 "$setupFolder\state.json" | ConvertFrom-Json; $wanted = [ordered]@{}; $first.system.PSObject.Properties | ForEach-Object { $wanted[$_.Name] = $_.Value }
$before = Read-System $first.ids
$different = @(Unlike $wanted $before)
Check '[restore] this Windows differs from the first one before the run, or the comparison means nothing' ($different.Count -gt 5) "$($different.Count) of $($wanted.Count) values differ"
if ($broken) {
  Info 'broken on purpose: this run must fail'
  $p = Get-Content -Raw -Encoding UTF8 $setupFile | ConvertFrom-Json; $lost = ($different[0] -split ' \| ')[0]; $p.windows = @($p.windows | Where-Object { $_ -ne $lost }); [IO.File]::WriteAllText($setupFile, ($p | ConvertTo-Json -Depth 20), $utf8)
  $t = (Get-Content -Raw "$setupFolder\my-pc.settings.json") -replace '#123456', '#654321'; [IO.File]::WriteAllText("$setupFolder\my-pc.settings.json", $t, $utf8)
}

$text = RunCli $cli @('profile', 'run', '--in', $setupFile); $text | Set-Content 'C:\Host\out\1-preview.txt' -Encoding UTF8
Check '[restore] the plan names both apps and changes nothing' ($text -match 'install +Notepad\+\+' -and $text -match 'install +7-Zip' -and $text -match 'nothing changed' -and @(Unlike $before (Read-System $first.ids)).Count -eq 0 -and -not (In-Winget 'Notepad++.Notepad++') -and (Records).Count -eq 0)

$text = RunCli $cli @('profile', 'run', '--in', $setupFile, '--apply'); $text | Set-Content 'C:\Host\out\2-run.txt' -Encoding UTF8
Check '[restore] both apps are installed, says winget itself' ((In-Winget 'Notepad++.Notepad++') -and (In-Winget '7zip.7zip'))
$unlike = @(Unlike $wanted (Read-System $first.ids))
Check "[restore] every value of the first Windows is here, read with Windows' own tools" ($unlike.Count -eq 0) $(if ($unlike.Count) { ($unlike | Select-Object -First 12) -join '; ' } else { "$($wanted.Count) values" })
Check '[restore] apps that have not made their settings file yet are waiting, and no file is made for them' ([regex]::Matches($text, 'start the app once').Count -gt 0 -and @($files.Values | Where-Object { Test-Path $_ }).Count -eq 0)
$runs = @(Records); Check '[restore] one run is recorded' ($runs.Count -eq 1) "$($runs.Count)"
$one = $runs[0].Directory.Name

Write-Settings $fresh; $hashes = @{}; foreach ($a in $files.Keys) { $hashes[$a] = (Get-FileHash $files[$a]).Hash }
$stays = (Read-Settings).Stays
$text = RunCli $cli @('profile', 'run', '--in', $setupFile, '--apply'); $text | Set-Content 'C:\Host\out\3-run-again.txt' -Encoding UTF8
$now = Read-Settings
$off = @(for ($i = 0; $i -lt 4; $i++) { if ($now.Travels[$i] -ne $first.travels[$i]) { "wanted '$($first.travels[$i])', is '$($now.Travels[$i])'" } })
Check '[again] the four apps have the settings of the first PC' ($off.Count -eq 0) ($off -join '; ')
Check "[again] what is this PC's own stays: sessions, keys, window places, paths" (($now.Stays -join '|') -eq ($stays -join '|')) ($now.Stays -join ' | ')
$runs = @(Records); $two = $runs[-1].Directory.Name
$second = Get-Content -Raw -Encoding UTF8 $runs[-1].FullName | ConvertFrom-Json
Check '[again] the second run changed the app settings only' ($runs.Count -eq 2 -and @($second.windows | Where-Object { @($_.changes).Count -gt 0 }).Count -eq 0 -and @($second.apps | Where-Object { $_.status -ne 'AlreadyInstalled' }).Count -eq 0)

$text = RunCli $cli @('profile', 'run', '--in', $setupFile, '--apply'); $text | Set-Content 'C:\Host\out\4-run-third.txt' -Encoding UTF8
# Before the sign-out the accessibility shortcuts are stored but not in effect: the run may be recorded for that, but it writes nothing and says what is left.
$third = @(Records | Select-Object -Skip 2 | ForEach-Object { Get-Content -Raw -Encoding UTF8 $_.FullName | ConvertFrom-Json })
$wrote = @($third | ForEach-Object { @($_.windows | ForEach-Object { $_.changes }) + @($_.config | ForEach-Object { $_.written }) } | Where-Object { $_ })
Check '[again] a third run writes nothing, and names a sign-out that is still due' ($wrote.Count -eq 0 -and $text -notmatch '(?m)^ +change ' -and ($text -match 'already in place' -or $text -match 'Sign out and back in to finish'))

if (-not $broken) { $text = RunCli $cli @('windows', 'revert', '--run', $one, '--apply'); $text | Set-Content 'C:\Host\out\5-undo.txt' -Encoding UTF8 }
$left = @(Unlike $before (Read-System $first.ids))
Check '[undo] every Windows value is what it was before the run' ($left.Count -eq 0) (($left | Select-Object -First 12) -join '; ')

# The app settings are undone in the window, where the owner would do it.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$A = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]
$proc = Start-Process $appExe -ArgumentList '--no-elevate' -PassThru
$dl = (Get-Date).AddSeconds(60); while ($proc.MainWindowHandle -eq 0 -and (Get-Date) -lt $dl) { Start-Sleep -Milliseconds 400; $proc.Refresh() }
Start-Sleep 8; $mainHandle = $proc.MainWindowHandle; $root = $A::FromHandle($mainHandle)
function Prop($p, $v) { New-Object System.Windows.Automation.PropertyCondition($p, $v) }
function UiAll([string]$name, $type) { @($root.FindAll($TS::Descendants, (Prop $A::NameProperty $name))) | Where-Object { $_.Current.ControlType -eq $type } }
function Shot([string]$name) { $r = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = New-Object Drawing.Bitmap $r.Width, $r.Height; $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen(0, 0, 0, 0, $bmp.Size); $bmp.Save("C:\Host\out\$name.png"); $g.Dispose(); $bmp.Dispose() }
function Confirm {
  for ($t = 0; $t -lt 60; $t++) {
    $w = @($root.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::Window))) | Select-Object -First 1
    if (-not $w) { $w = @($A::RootElement.FindAll($TS::Children, (Prop $A::ProcessIdProperty $proc.Id))) | Where-Object { $_.Current.NativeWindowHandle -ne 0 -and $_.Current.NativeWindowHandle -ne $mainHandle.ToInt32() } | Select-Object -First 1 }
    $pick = if ($w) { @($w.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::Button))) | Where-Object { $_.Current.Name -match '^Undo' } | Select-Object -First 1 }
    if ($pick) { $pick.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 4; return $true }
    Start-Sleep -Milliseconds 300
  }
  $false
}
try {
  $more = @($root.FindAll($TS::Descendants, (Prop $A::NameProperty 'More'))) | Where-Object { $_.GetCurrentPropertyValue($A::IsTogglePatternAvailableProperty) } | Select-Object -First 1
  $more.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -Milliseconds 800
  $nav = @($A::RootElement.FindAll($TS::Descendants, (Prop $A::NameProperty 'Backups'))) | Where-Object { $_.Current.ControlType -eq $CT::RadioButton } | Select-Object -First 1
  $nav.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep 3
  Shot 'pc-setup-tab'
  (UiAll 'App settings' $CT::RadioButton | Select-Object -First 1).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep 3
  Shot 'app-settings-before-undo'
  $offered = @(UiAll 'Undo last change' $CT::Button).Count; $confirmed = 0
  if (-not $broken) { for ($n = 0; $n -lt $offered; $n++) { $u = @(UiAll 'Undo last change' $CT::Button)[$n]; if ($u) { $u.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); if (Confirm) { $confirmed++ } } } }
  Shot 'app-settings-after-undo'
  Check '[undo] the window offers Undo for the four apps the setup changed' ($offered -eq 4) "$offered offered, $confirmed confirmed"
} catch { Say "FAIL  [undo] the window test stopped: $($_.Exception.Message)" }
finally { if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force } }
$notBack = @($files.Keys | Where-Object { (Get-FileHash $files[$_]).Hash -ne $hashes[$_] })
Check '[undo] the four settings files are byte for byte what they were' ($notBack.Count -eq 0) ($notBack -join ', ')
Check '[undo] the installed apps stay' ((In-Winget 'Notepad++.Notepad++') -and (In-Winget '7zip.7zip'))
Say "== done $(Get-Date -Format s)"
