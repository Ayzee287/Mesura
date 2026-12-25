# Inside Windows Sandbox: a PC setup must never cost the second PC an app nobody chose to remove. Two runs, two disposable Windows; what is installed is read with Get-AppxPackage, never with Mesura.
#   first run          this Windows gets some apps, Mesura removes a few of them, and the setup is saved: once by this build, once by the published 1.0.0 (a real file with its mistake in it).
#                      results\carry holds both files;
#   second run, -Carry results\carry of the first one: a Windows with another set of apps opens and runs them, unconfirmed, confirmed, undone, killed half way and run again, from the command line and
#                      in the window. At the end 1.0.0 opens the same files, which shows what the mistake did and that the new file is harmless there too.
# The apps are stand-ins with the real package names (stand-in-apps.ps1): they prove how Windows and Mesura behave, not that a real app's size or licence is right. Windows keeps no copy of a stand-in, so
# the copy Undo needs is put there again (staged) before each Undo.
# A file break-on-purpose.txt beside the packages runs the restore with 1.0.0 instead of this build: the report must then be full of FAIL, or its PASS means nothing.
# Packages: packages.json (cli = Mesura\cli\mesura.exe, with Mesura.exe one folder above; old = the cli of the published 1.0.0).
. 'C:\Host\tools\sandbox\inside\common.ps1'
. 'C:\Host\tools\sandbox\inside\stand-in-apps.ps1'
$ErrorActionPreference = 'Continue'
$restoring = Test-Path 'C:\Host\carry\new.profile.json'
Say "== backup-apps, $(if ($restoring) { 'the second Windows: restore' } else { 'the first Windows: save' }) $(Get-Date -Format s) on $([Environment]::OSVersion.Version) (admin: $(Is-Admin))"
$cli = Join-Path 'C:\Host\packages' $packages.cli; $appExe = Join-Path (Split-Path (Split-Path $cli)) 'Mesura.exe'; $oldCli = Join-Path 'C:\Host\packages' $packages.old
Info "this build: $((Get-Item $cli).VersionInfo.ProductVersion)" (Get-FileHash $cli).Hash
Info "the earlier one: $((Get-Item $oldCli).VersionInfo.ProductVersion)" (Get-FileHash $oldCli).Hash
$history = Join-Path $data 'Setup\history'; $utf8 = New-Object Text.UTF8Encoding $false

$weather = 'Microsoft.BingWeather'; $news = 'Microsoft.BingNews'; $solitaire = 'Microsoft.MicrosoftSolitaireCollection'; $maps = 'Microsoft.WindowsMaps'; $tips = 'Microsoft.Getstarted'
$netflix = '4DF9E0F8.Netflix'; $spotify = 'SpotifyAB.SpotifyMusic'; $own = 'Contoso.MyOwnApp'
$all = @($weather, $news, $solitaire, $maps, $tips, $netflix, $spotify, $own)
function Here { @(Get-AppxPackage | Where-Object { $all -contains $_.Name } | ForEach-Object { $_.Name } | Sort-Object) }
function Is-Here([string[]]$apps) { $want = @($apps | Sort-Object); $have = @(Here); ($want -join '|') -eq ($have -join '|') }
function Names([string[]]$apps) { ($apps | ForEach-Object { ($_ -split '\.')[-1] }) -join ', ' }
# Each app gets a file of its own data: an app that "stays" but was removed and put back would have lost it.
function Data-File([string]$name) { $p = Get-AppxPackage -Name $name; if ($p) { Join-Path $env:LOCALAPPDATA "Packages\$($p.PackageFamilyName)\LocalState\notes.txt" } }
function Give([string[]]$apps) {
  foreach ($a in $apps) {
    if (-not (Get-AppxPackage -Name $a)) { try { Add-AppxPackage -Path (New-StandIn $a) -AllowUnsigned -ErrorAction Stop } catch { Info "the stand-in $a couldn't be installed" $_.Exception.Message } }
    $f = Data-File $a; if ($f) { New-Item -ItemType Directory -Force (Split-Path $f) | Out-Null; Set-Content $f "mine: $a" }
  }
}
function Data-Kept([string[]]$apps) { @($apps | Where-Object { $f = Data-File $_; -not $f -or -not (Test-Path $f) -or (Get-Content $f) -ne "mine: $_" }).Count -eq 0 }
function Keep-Copy([string[]]$apps) { foreach ($a in $apps) { if (-not (Get-AppxPackage -AllUsers -Name $a)) { try { Add-AppxPackage -Path (New-StandIn $a) -Stage -AllowUnsigned -ErrorAction Stop } catch { Info "staging $a" $_.Exception.Message } } } }
function Records { @(Get-ChildItem $history -Recurse -Filter 'run.json' -ErrorAction SilentlyContinue | Sort-Object { $_.Directory.Name }) }
function Extensions { (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name HideFileExt -ErrorAction SilentlyContinue).HideFileExt }
$script:n = 0
function Mesura([string]$exe, [string]$what, [string[]]$arguments) {
  $script:n++; $text = RunCli $exe $arguments; $script:exit = $LASTEXITCODE
  "> $($arguments -join ' ')`r`n$text`r`nexit $script:exit" | Set-Content ("C:\Host\out\{0:00}-$what.txt" -f $script:n) -Encoding UTF8
  $text
}
function Read-Setup([string]$file) { Get-Content -Raw -Encoding UTF8 $file | ConvertFrom-Json }

if (-not $restoring) {
  $carry = 'C:\Host\out\carry'; New-Item -ItemType Directory -Force $carry | Out-Null
  # A Windows nobody has touched: nothing may be saved as somebody's choice that is only the way this Windows came (a file with nothing in it isn't written).
  $null = Mesura $cli 'save-untouched' @('profile', 'save', '--out', "$carry\untouched.profile.json")
  $u = if (Test-Path "$carry\untouched.profile.json") { Read-Setup "$carry\untouched.profile.json" } else { $null }
  Check '[save] on an untouched Windows no app is saved as removed' (-not $u -or (-not $u.removedApps -and @($u.windows | Where-Object { $_ -like 'apps.remove-*' }).Count -eq 0))
  Check '[save] on an untouched Windows no setting is saved as somebody''s choice' (@($u.windows | Where-Object { $_ }).Count -eq 0) "$(@($u.windows | Where-Object { $_ }).Count): $($u.windows -join ', ')"
  $null = Mesura $oldCli 'old-save-untouched' @('profile', 'save', '--out', "$carry\old-untouched.profile.json")
  $o = Read-Setup "$carry\old-untouched.profile.json"
  Info '[1.0.0] the same Windows, saved by 1.0.0' "$(@($o.windows).Count) single settings, $(@($o.windows | Where-Object { $_ -like 'apps.remove-*' }).Count) of them remove apps"

  # Weather, Solitaire and Netflix were here and are removed; News was never here, and Mesura is asked for it all the same; of the four promoted streaming apps only Netflix was here;
  # Maps was removed, put back by Undo and uninstalled in Windows later; Tips was removed and installed again; the user's own app stays.
  Give @($weather, $solitaire, $netflix, $maps, $tips, $own)
  Check '[save] the stand-ins are installed on the first Windows' (Is-Here @($weather, $solitaire, $netflix, $maps, $tips, $own)) (Names (Here))
  $text = Mesura $cli 'remove' @('windows', 'apply', '--id', 'apps.remove-bing-weather,apps.remove-solitaire,apps.remove-promoted-streaming,apps.remove-bing-news,apps.remove-tips,explorer.show-extensions', '--apply', '--no-restore-point')
  $text = Mesura $cli 'remove-maps' @('windows', 'apply', '--id', 'apps.remove-maps', '--apply', '--no-restore-point')
  $run = if ($text -match 'history run ([0-9A-Za-z-]+)') { $Matches[1] } else { '' }
  Keep-Copy @($maps); $null = Mesura $cli 'undo-maps' @('windows', 'revert', '--run', $run, '--apply')
  Check '[save] Undo on the first Windows brought Maps back' ((Here) -contains $maps)
  Get-AppxPackage -Name $maps | Remove-AppxPackage; Give @($tips)
  Check '[save] the first Windows ends with Tips and the user''s own app' (Is-Here @($tips, $own)) (Names (Here))

  $null = Mesura $cli 'save' @('profile', 'save', '--out', "$carry\new.profile.json")
  $new = Read-Setup "$carry\new.profile.json"
  Check '[save] the file names exactly the three apps that were really removed here' ((@($new.removedApps | Sort-Object) -join '|') -eq ((@($weather, $solitaire, $netflix) | Sort-Object) -join '|')) (@($new.removedApps) -join ', ')
  Check '[save] no entry that removes an app stands among the settings' (@($new.windows | Where-Object { $_ -like 'apps.remove-*' }).Count -eq 0) (@($new.windows) -join ', ')
  $null = Mesura $oldCli 'old-save' @('profile', 'save', '--out', "$carry\old.profile.json")
  $old = Read-Setup "$carry\old.profile.json"; $wrong = @($old.windows | Where-Object { $_ -like 'apps.remove-*' })
  Check '[1.0.0] the same PC saved by 1.0.0 lists apps that were never here as removed (the mistake, in a real file)' ($wrong -contains 'apps.remove-bing-news') "$($wrong.Count) entries"
  [IO.File]::WriteAllText("$carry\level.profile.json", '{ "kind": "Mesura.SetupProfile", "schemaVersion": 1, "name": "level", "windowsPresets": [ "maximum-performance" ] }', $utf8)
  Remove-Item "$carry\untouched.profile.json", "$carry\old-untouched.profile.json" -ErrorAction SilentlyContinue
  Say "== done $(Get-Date -Format s)"; return
}

# ---- the second Windows -----------------------------------------------------------------------------------------------------------------------------------------------------
$tool = $cli; if (Test-Path 'C:\Host\packages\break-on-purpose.txt') { Info 'broken on purpose: 1.0.0 does the restoring, this run must fail'; $tool = $oldCli }
$setups = 'C:\setup'; Copy-Item 'C:\Host\carry' $setups -Recurse; $new = "$setups\new.profile.json"; $old = "$setups\old.profile.json"
$start = @($weather, $solitaire, $news, $netflix, $spotify, $own)   # News, Spotify and the user's own app were never on the first PC
Give $start
Check '[restore] the second Windows has another set of apps' ((Is-Here $start) -and (Data-Kept $start)) (Names (Here))
if (-not (Is-Here $start)) { Say "== done $(Get-Date -Format s)"; return }

# the file of 1.0.0, with the entries that are there by mistake
# 1.0.0 also saved Windows Search as "off", because this Windows came that way. Here it is on, and stays on until somebody confirms.
Set-Service WSearch -StartupType Automatic
function Search-Start { (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\WSearch' -Name Start).Start }
$text = Mesura $tool 'old-file-preview' @('profile', 'run', '--in', $old)
Check '[old file] the preview offers no removal and names what stays' ($text -match '4\. Apps to remove' -and $text -match [regex]::Escape("${news}: stays") -and $text -notmatch 'unless you add --remove-app')
$null = Mesura $tool 'old-file-run' @('profile', 'run', '--in', $old, '--apply')
Check '[old file] after the run every app is still installed, with its data' ((Is-Here $start) -and (Data-Kept $start)) (Names (Here))
Check '[old file] Windows Search, saved as off by chance, is named and still on' ((Read-Setup $old).windows -contains 'services.windows-search-off' -and $text -match '--confirm services\.windows-search-off' -and (Search-Start) -eq 2) "start type $(Search-Start)"
$null = Mesura $tool 'old-file-confirmed' @('profile', 'run', '--in', $old, '--apply', '--confirm', 'services.windows-search-off')
Check '[old file] confirmed, it is switched off, and still no app is gone' ((Search-Start) -eq 4 -and (Is-Here $start) -and (Data-Kept $start)) "start type $(Search-Start)"
Check '[old file] its settings were restored' ((Extensions) -eq 0) "HideFileExt $(Extensions)"
Give $start

# a level named in a file
$null = Mesura $tool 'level-run' @('profile', 'run', '--in', "$setups\level.profile.json", '--apply')
Check '[level] Maximum performance from a file removes no app' ((Is-Here $start) -and (Data-Kept $start)) (Names (Here))
Give $start

# the new file: seen, not confirmed, wrongly confirmed, confirmed
Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced' -Name HideFileExt -Value 1 -Type DWord
$records = (Records).Count
$text = Mesura $tool 'preview' @('profile', 'run', '--in', $new)
Check '[preview] it offers the three apps by name, says Spotify stays, and changes nothing' (@($weather, $solitaire, $netflix | Where-Object { $text -match [regex]::Escape("--remove-app $_") }).Count -eq 3 -and $text -match [regex]::Escape("${spotify}: stays") `
    -and $text -notmatch [regex]::Escape($news) -and (Is-Here $start) -and (Data-Kept $start) -and (Records).Count -eq $records)
$null = Mesura $tool 'run-unconfirmed' @('profile', 'run', '--in', $new, '--apply')
Check '[not confirmed] the settings are restored and every app stays, with its data' ((Extensions) -eq 0 -and (Is-Here $start) -and (Data-Kept $start)) (Names (Here))
$records = (Records).Count
$text = Mesura $tool 'run-not-offered' @('profile', 'run', '--in', $new, '--apply', '--remove-app', $news, '--remove-app', $weather)
Check '[not offered] naming an app the file never said was removed is refused before anything starts' ($script:exit -eq 2 -and (Is-Here $start) -and (Data-Kept $start) -and (Records).Count -eq $records) "exit $($script:exit)"
$null = Mesura $tool 'run-confirmed' @('profile', 'run', '--in', $new, '--apply', '--remove-app', $netflix)
$rest = @($start | Where-Object { $_ -ne $netflix })
Check '[confirmed] only the named app is gone; Spotify, of the same entry, stays with its data' ((Is-Here $rest) -and (Data-Kept $rest)) (Names (Here))
$undo = @(Records)[-1].Directory.Name
$null = Mesura $tool 'run-confirmed-again' @('profile', 'run', '--in', $new, '--apply', '--remove-app', $netflix)
Check '[confirmed] the same command again changes nothing and is no error' ($script:exit -eq 0 -and (Is-Here $rest) -and (Data-Kept $rest)) "exit $($script:exit)"
Keep-Copy @($netflix); $null = Mesura $tool 'undo' @('windows', 'revert', '--run', $undo, '--apply')
Check '[undo] the app is back and no other was touched' ((Is-Here $start) -and (Data-Kept $rest)) (Names (Here))
Give $start

# stopped in the middle, then again
$before = @(Records | ForEach-Object { $_.Directory.Name })
$p = Start-Process $tool -ArgumentList 'profile', 'run', '--in', $new, '--apply', '--remove-app', $weather, '--remove-app', $solitaire, '--remove-app', $netflix -PassThru -WindowStyle Hidden
$limit = (Get-Date).AddSeconds(120); while ((@(Here).Count -eq $start.Count) -and -not $p.HasExited -and (Get-Date) -lt $limit) { }
$killed = -not $p.HasExited; if ($killed) { Stop-Process -Id $p.Id -Force }; Start-Sleep 4
$half = @(Here); $gone = @($start | Where-Object { $half -notcontains $_ })
Check '[killed] the run was killed after some of the apps went, not all' ($killed -and $gone.Count -ge 1 -and $gone.Count -lt 3) "gone: $(Names $gone)"
$stay = @($news, $spotify, $own)
Check '[killed] no app that was not named is gone' (@($stay | Where-Object { $half -notcontains $_ }).Count -eq 0 -and (Data-Kept $stay)) (Names $half)
$text = Mesura $tool 'after-the-kill' @('history', 'list')
$left = @(Records | Where-Object { $before -notcontains $_.Directory.Name }) | Select-Object -Last 1
$found = if ($left) { @((Get-Content -Raw -Encoding UTF8 $left.FullName | ConvertFrom-Json).windows | ForEach-Object { $_.changes } | Where-Object { $_.kind -eq 'Appx' } | ForEach-Object { $_.name }) } else { @() }
Check '[killed] the next start finds the run and names exactly the apps that went' ($left -and ((@($found | Sort-Object) -join '|') -eq (@($gone | Sort-Object) -join '|'))) "recorded: $(Names $found)"
Keep-Copy $gone; $null = Mesura $tool 'undo-the-killed-run' @('windows', 'revert', '--run', $left.Directory.Name, '--apply')
Check '[killed] its Undo brings them back' (Is-Here $start) (Names (Here))
$null = Mesura $tool 'run-after-the-kill' @('profile', 'run', '--in', $new, '--apply', '--remove-app', $weather, '--remove-app', $solitaire, '--remove-app', $netflix)
Check '[again] the repeated run removes the three named apps and nothing else' ((Is-Here $stay) -and (Data-Kept $stay)) (Names (Here))
Give $start

# ---- the window: what the user sees and ticks -----------------------------------------------------------------------------------------------------------------------------------
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$A = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]
$settings = Join-Path $data 'Setup\app-settings.json'
function Prop($p, $v) { New-Object System.Windows.Automation.PropertyCondition($p, $v) }
function Shot([string]$name) { $r = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = New-Object Drawing.Bitmap $r.Width, $r.Height; $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen(0, 0, 0, 0, $bmp.Size); $bmp.Save("C:\Host\out\$name.png"); $g.Dispose(); $bmp.Dispose() }
function Open-Window([string]$language) {
  # The setup stands under Recent PC setups, so no file dialog has to be driven.
  $prefs = if (Test-Path $settings) { Get-Content -Raw -Encoding UTF8 $settings | ConvertFrom-Json } else { [pscustomobject]@{} }
  $prefs | Add-Member -Force Language $language
  $prefs | Add-Member -Force RecentProfiles @(@{ Path = $new; Name = 'new'; LastUsedUtc = '2026-12-24T09:00:00Z'; Action = 'Saved' })
  New-Item -ItemType Directory -Force (Split-Path $settings) | Out-Null; [IO.File]::WriteAllText($settings, ($prefs | ConvertTo-Json -Depth 12), $utf8)
  $script:proc = Start-Process $appExe -ArgumentList '--no-elevate' -PassThru
  $dl = (Get-Date).AddSeconds(60); while ($proc.MainWindowHandle -eq 0 -and (Get-Date) -lt $dl) { Start-Sleep -Milliseconds 400; $proc.Refresh() }
  Start-Sleep 8; $script:handle = $proc.MainWindowHandle; $script:root = $A::FromHandle($handle)
  $words = Get-Content -Raw -Encoding UTF8 "C:\Host\packages\$language.json" | ConvertFrom-Json
  $script:w = $words
  $more = @($root.FindAll($TS::Descendants, (Prop $A::NameProperty $words.'Nav.More'))) | Where-Object { $_.GetCurrentPropertyValue($A::IsTogglePatternAvailableProperty) } | Select-Object -First 1
  $more.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -Milliseconds 800
  $nav = @($A::RootElement.FindAll($TS::Descendants, (Prop $A::NameProperty $words.'Nav.Backups'))) | Where-Object { $_.Current.ControlType -eq $CT::RadioButton } | Select-Object -First 1
  $nav.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep 3
  $open = @($root.FindAll($TS::Descendants, (Prop $A::NameProperty $words.'Profiles.OpenRecent'))) | Where-Object { $_.Current.ControlType -eq $CT::Button } | Select-Object -Last 1
  $open.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
  $dl = (Get-Date).AddSeconds(90); do { Start-Sleep 1; $boxes = @(Boxes) } while ($boxes.Count -eq 0 -and (Get-Date) -lt $dl)
}
function Boxes { @($root.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::CheckBox))) | Where-Object { $_.Current.Name -like "$($w.'Profiles.RemovePrefix'.Trim())*" } }
function Ticked($box) { $box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq 'On' }
function Reveal($e) { try { $e.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView() } catch { try { $e.SetFocus() } catch { } }; Start-Sleep -Milliseconds 700 }
function Run-Button { @($root.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::Button))) | Where-Object { $_.Current.Name -in $w.'Profiles.Run', $w.'Profiles.RunAgain' } | Select-Object -First 1 }
function Dialog {
  for ($t = 0; $t -lt 60; $t++) {
    $d = @($root.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::Window))) | Select-Object -First 1
    if (-not $d) { $d = @($A::RootElement.FindAll($TS::Children, (Prop $A::ProcessIdProperty $proc.Id))) | Where-Object { $_.Current.NativeWindowHandle -ne 0 -and $_.Current.NativeWindowHandle -ne $handle.ToInt32() } | Select-Object -First 1 }
    if ($d) { return $d }; Start-Sleep -Milliseconds 300
  }
}
function Texts($e) { @($e.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::Text)) | ForEach-Object { $_.Current.Name }) }
function Press($dialog, [string]$name) { (@($dialog.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::Button))) | Where-Object { $_.Current.Name -eq $name } | Select-Object -First 1).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
try {
  Open-Window 'ru'; $boxes = @(Boxes); if ($boxes) { Reveal $boxes[-1] }; Shot 'window-ru'
  Check '[window, Russian] three apps are offered and none is ticked' ($boxes.Count -eq 3 -and @($boxes | Where-Object { Ticked $_ }).Count -eq 0) (($boxes | ForEach-Object { $_.Current.Name }) -join '; ')
  Stop-Process -Id $proc.Id -Force; Start-Sleep 3

  Open-Window 'en'; $boxes = @(Boxes); if ($boxes) { Reveal $boxes[-1] }; Shot 'window-en'
  Check '[window] three apps are offered and none is ticked' ($boxes.Count -eq 3 -and @($boxes | Where-Object { Ticked $_ }).Count -eq 0) (($boxes | ForEach-Object { $_.Current.Name }) -join '; ')
  (Run-Button).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); $d = Dialog; $said = (Texts $d) -join ' | '; Shot 'window-confirm-none'
  Check '[window] without a tick the confirmation says that no app is removed' ($said -match [regex]::Escape($w.'Profiles.NoneTicked')) $said
  Press $d $w.'Common.Cancel'; Start-Sleep 2

  # with the keyboard, as a user without a mouse would: focus on the box, then the space bar
  $box = @(Boxes) | Where-Object { $_.Current.Name -eq 'Remove Weather' } | Select-Object -First 1
  Reveal $box; $box.SetFocus(); Start-Sleep -Milliseconds 500
  Check '[window] the keyboard is on that box' ($box.Current.HasKeyboardFocus -and $A::FocusedElement.Current.Name -eq 'Remove Weather') $A::FocusedElement.Current.Name
  [System.Windows.Forms.SendKeys]::SendWait(' '); Start-Sleep 1
  Check '[window] the space bar ticks the app that has the focus, and only it' ((Ticked $box) -and @(Boxes | Where-Object { Ticked $_ }).Count -eq 1); Shot 'window-ticked'
  (Run-Button).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); $d = Dialog; $texts = Texts $d; Shot 'window-confirm-weather'
  Check '[window] the confirmation names the ticked app and no other' ((@($texts | Where-Object { $_ -like 'Remove *' }) -join '|') -eq 'Remove Weather') (@($texts | Where-Object { $_ -like 'Remove *' }) -join '; ')
  Press $d $w.'Profiles.Run'
  $limit = (Get-Date).AddSeconds(240); while ((Here) -contains $weather -and (Get-Date) -lt $limit) { Start-Sleep 2 }
  $limit = (Get-Date).AddSeconds(120); while (((Run-Button) -eq $null -or -not (Run-Button).Current.IsEnabled) -and (Get-Date) -lt $limit) { Start-Sleep 2 }
  Start-Sleep 3; $boxes = @(Boxes); if ($boxes) { Reveal $boxes[-1] }; Shot 'window-after'
  $rest = @($start | Where-Object { $_ -ne $weather })
  Check '[window] only the ticked app is gone; every other has its data' ((Is-Here $rest) -and (Data-Kept $rest)) (Names (Here))
  Check '[window] the two that were not ticked are still on offer, unticked' ($boxes.Count -eq 2 -and @($boxes | Where-Object { Ticked $_ }).Count -eq 0) (($boxes | ForEach-Object { $_.Current.Name }) -join '; ')
} catch { Say "FAIL  [window] the test stopped: $($_.Exception.Message) $($_.InvocationInfo.PositionMessage -replace '\s+', ' ')"; Shot 'window-stopped' }
finally { if ($proc -and -not $proc.HasExited) { Stop-Process -Id $proc.Id -Force } }
Give $start

# ---- what 1.0.0 does with these files -----------------------------------------------------------------------------------------------------------------------------------------
$null = Mesura $oldCli 'old-build-new-file' @('profile', 'run', '--in', $new, '--apply')
Check '[1.0.0, new file] an older Mesura opens the new file and removes no app' ((Is-Here $start) -and (Data-Kept $start)) (Names (Here))
Give $start
# A PC where Maximum performance was chosen and is wholly in place is saved with the level's name in "levels" (LevelTransferTests; whole files: level-files.ps1). Here the name is put into the file this
# build saved, to look at it alone.
$named = "$setups\new-with-level.profile.json"; $file = Read-Setup $new; $file | Add-Member -Force levels @('maximum-performance'); [IO.File]::WriteAllText($named, ($file | ConvertTo-Json -Depth 12), $utf8)
$null = Mesura $tool 'new-file-with-level' @('profile', 'run', '--in', $named, '--apply')
Check '[new file with a level] this build removes no app' ((Is-Here $start) -and (Data-Kept $start)) (Names (Here))
Give $start
$null = Mesura $oldCli 'old-build-new-file-with-level' @('profile', 'run', '--in', $named, '--apply')
Check '[1.0.0, new file with a level] an older Mesura removes no app' ((Is-Here $start) -and (Data-Kept $start)) (Names (Here))
Give $start
$null = Mesura $oldCli 'old-build-old-file' @('profile', 'run', '--in', $old, '--apply')
Check '[1.0.0, old file] the mistake is real: 1.0.0 removes apps nobody chose from this Windows' ((Here) -notcontains $news -and (Here) -notcontains $spotify) "left: $(Names (Here))"
Say 'NOT COVERED: the real apps (their licences and where Windows takes a copy from), an app that is running while it is removed.'
Say "== done $(Get-Date -Format s)"
