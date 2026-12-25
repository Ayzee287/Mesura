# Inside Windows Sandbox: PC setups that carry a level, opened by this build and by the unchanged, published 1.0.0. Which apps are installed is read with Get-AppxPackage and what is set with PowerShell,
# powercfg and Get-MMAgent, never with Mesura.
#   The files are the ones LevelInSetupFileTests pins to what this code writes (tests\Mesura.Core.Tests\Fixtures\setup-files), because in the Sandbox, whose disks and network adapters can't be judged, no level
#   counts as wholly in place and so none can be saved by name from here; at the end both levels are applied, saved and run from the window as a user would, but those files name no level. maximum-performance.794250d is the same setup as the earlier candidate wrote it, with the level's name where 1.0.0 looks.
#   The apps are stand-ins with the real package names (stand-in-apps.ps1): every app Maximum performance removes by itself, two promoted ones and one of the user's own.
# A file break-on-purpose.txt beside the packages puts the old format in the place of the new one: "[1.0.0, Maximum performance] no app was removed" and both "[window of 1.0.0, saved ...] no app was
# removed" must then FAIL, or their PASS means nothing.
# Packages: packages.json (cli = Mesura\cli\mesura.exe with Mesura.exe one folder above; old = the cli of the published 1.0.0, also with its Mesura.exe one folder above), level-files\*.json, windows.catalog.json, en.json, ru.json.
. 'C:\Host\tools\sandbox\inside\common.ps1'
. 'C:\Host\tools\sandbox\inside\stand-in-apps.ps1'
$ErrorActionPreference = 'Continue'
Say "== level-files $(Get-Date -Format s) on $([Environment]::OSVersion.Version) (admin: $(Is-Admin))"
$cli = Join-Path 'C:\Host\packages' $packages.cli; $appExe = Join-Path (Split-Path (Split-Path $cli)) 'Mesura.exe'; $oldCli = Join-Path 'C:\Host\packages' $packages.old
Info "this build: $((Get-Item $cli).VersionInfo.ProductVersion)" (Get-FileHash $cli).Hash
Info "the published one: $((Get-Item $oldCli).VersionInfo.ProductVersion)" (Get-FileHash $oldCli).Hash
$history = Join-Path $data 'Setup\history'; $utf8 = New-Object Text.UTF8Encoding $false
$setups = 'C:\setup'; New-Item -ItemType Directory -Force $setups | Out-Null; Copy-Item 'C:\Host\packages\level-files\*.json' $setups
$reference = "$setups\recommended-gaming.profile.json"; $maximum = "$setups\maximum-performance.profile.json"; $oldFormat = "$setups\maximum-performance.794250d.profile.json"
if (Test-Path 'C:\Host\packages\break-on-purpose.txt') { Info 'broken on purpose: the old format stands in for the new one; "no app was removed" must fail for 1.0.0 with Maximum performance and in its window with both saved files'; Copy-Item $oldFormat $maximum -Force }
foreach ($f in $reference, $maximum, $oldFormat) { Info "file $(Split-Path -Leaf $f)" (Get-FileHash $f).Hash }

# ---- the catalog, read without Mesura ---------------------------------------------------------------------------------------------------------------------------------------------
$json = [IO.File]::ReadAllText('C:\Host\packages\windows.catalog.json'); $json = [regex]::Replace($json, '(?m)^\s*//.*$', ''); $json = [regex]::Replace($json, ',(\s*[}\]])', '$1')
$catalog = @{}; $levels = $json | ConvertFrom-Json; foreach ($o in $levels.operations) { $catalog[$o.id] = $o }
$byLevel = @(($levels.presets | Where-Object { $_.id -eq 'maximum-performance' }).operations | ForEach-Object { $catalog[$_].appx } | Where-Object { $_ } | ForEach-Object { if ($_ -is [string]) { $_ } else { $_.name } })
$solitaire = 'Microsoft.MicrosoftSolitaireCollection'; $own = 'Contoso.MyOwnApp'
$all = @($byLevel + '4DF9E0F8.Netflix' + 'SpotifyAB.SpotifyMusic' + $own | Sort-Object -Unique)
function Here { @(Get-AppxPackage | Where-Object { $all -contains $_.Name } | ForEach-Object { $_.Name } | Sort-Object) }
function Give { foreach ($a in $all) { if (-not (Get-AppxPackage -Name $a)) { try { Add-AppxPackage -Path (New-StandIn $a) -AllowUnsigned -ErrorAction Stop } catch { Info "the stand-in $a couldn't be installed" $_.Exception.Message } } } }
function Keep-Copy([string]$a) { if (-not (Get-AppxPackage -AllUsers -Name $a)) { try { Add-AppxPackage -Path (New-StandIn $a) -Stage -AllowUnsigned -ErrorAction Stop } catch { Info "staging $a" $_.Exception.Message } } }
function Names([string[]]$apps) { if ($apps) { ($apps | ForEach-Object { ($_ -split '\.', 2)[-1] }) -join ', ' } else { 'none' } }

function Registry-Set($r) {
  $root = if ($r.hive -eq 'HKCU') { 'HKCU:' } else { 'HKLM:' }
  $v = (Get-ItemProperty -LiteralPath "$root\$($r.path)" -Name $r.name -ErrorAction SilentlyContinue).($r.name)
  if ($null -eq $v) { return [bool]$r.absentMatches }
  if ($r.setBits) { return ([long]$v -band [long]$r.setBits) -eq [long]$r.setBits }
  if ($r.clearBits) { return ([long]$v -band [long]$r.clearBits) -eq 0 }
  "$v" -eq "$($r.value)"
}
$script:scheme = ''
function Power-Set($p) {
  $text = (powercfg /qh $script:scheme $p.subgroup $p.setting 2>&1 | Out-String)
  if ($text -match 'Current AC Power Setting Index:\s+0x([0-9a-fA-F]+)') { [Convert]::ToInt64($Matches[1], 16) -eq [long]$p.ac } else { $null }
}
# yes, no, or "can't be read here" for one setting of the catalog
function State-Of([string]$id) {
  $o = $catalog[$id]; $parts = @()
  foreach ($r in @($o.registry | Where-Object { $_ })) { $parts += Registry-Set $r }
  if ($o.powerPlan) { $parts += $script:scheme -eq $o.powerPlan.scheme }
  foreach ($p in @($o.powerSettings | Where-Object { $_ })) { $s = Power-Set $p; if ($null -ne $s) { $parts += $s } }
  foreach ($s in @($o.system | Where-Object { $_ })) { $parts += (Get-MMAgent).MemoryCompression -eq ($s.value -eq 'enabled') }
  foreach ($t in @($o.tasks | Where-Object { $_ })) { if ($script:tasks.ContainsKey($t.path)) { $parts += $script:tasks[$t.path] -eq [bool]$t.enabled } }
  foreach ($f in @($o.features | Where-Object { $_ })) { if ($script:features.ContainsKey($f.name)) { $parts += $script:features[$f.name] -eq [bool]$f.enabled } }
  if ($parts.Count -eq 0) { "can't be read here" } elseif ($parts -contains $false) { 'no' } else { 'yes' }
}
function States([string[]]$ids) { $script:scheme = if ((powercfg /getactivescheme | Out-String) -match '([0-9a-f]{8}-[0-9a-f-]{27})') { $Matches[1] } else { '' }
  $script:tasks = @{}; Get-ScheduledTask -ErrorAction SilentlyContinue | ForEach-Object { $script:tasks["$($_.TaskPath)$($_.TaskName)"] = "$($_.State)" -ne 'Disabled' }
  $script:features = @{}; Get-CimInstance Win32_OptionalFeature -ErrorAction SilentlyContinue | Where-Object { $_.InstallState -in 1, 2 } | ForEach-Object { $script:features[$_.Name] = $_.InstallState -eq 1 }
  $h = [ordered]@{}; foreach ($i in $ids) { $h[$i] = State-Of $i }; $h }
# The values themselves, so that Undo has to bring back the old value and not just another one. Call it after States, which reads the plan, the tasks and the features.
function Raw-Of {
  $out = @("plan=$script:scheme", "compression=$((Get-MMAgent).MemoryCompression)")
  foreach ($i in $ids) { $o = $catalog[$i]
    foreach ($r in @($o.registry | Where-Object { $_ })) { $k = "$(if ($r.hive -eq 'HKCU') { 'HKCU:' } else { 'HKLM:' })\$($r.path)"; $v = (Get-ItemProperty -LiteralPath $k -Name $r.name -ErrorAction SilentlyContinue).($r.name); $out += "$k\$($r.name)=$(if ($null -eq $v) { 'absent' } else { "$v" })" }
    foreach ($p in @($o.powerSettings | Where-Object { $_ })) { $text = (powercfg /qh $script:scheme $p.subgroup $p.setting 2>&1 | Out-String); $out += "$($p.setting)=$(([regex]::Matches($text, 'Power Setting Index:\s+(0x[0-9a-fA-F]+)') | ForEach-Object { $_.Groups[1].Value }) -join '/')" }
    foreach ($s in @($o.services | Where-Object { $_ })) { $out += "service $($s.name)=$((Get-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$($s.name)" -Name Start -ErrorAction SilentlyContinue).Start)" }
    foreach ($x in @($o.tasks | Where-Object { $_ })) { $out += "task $($x.path)=$($script:tasks[$x.path])" }
    foreach ($f in @($o.features | Where-Object { $_ })) { $out += "feature $($f.name)=$($script:features[$f.name])" } }
  @($out | Sort-Object -Unique)
}
function Differs($before, $after) { @(Compare-Object @($before) @($after) | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" }) -join '; ' }
function Text-Of($states) { ($states.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join '|' }
function Records { @(Get-ChildItem $history -Recurse -Filter 'run.json' -ErrorAction SilentlyContinue | Sort-Object { $_.Directory.Name }) }
$script:n = 0
function Mesura([string]$exe, [string]$what, [string[]]$arguments) {
  $script:n++; $text = RunCli $exe $arguments; $script:exit = $LASTEXITCODE
  "> $($arguments -join ' ')`r`n$text`r`nexit $script:exit" | Set-Content ("C:\Host\out\{0:00}-$what.txt" -f $script:n) -Encoding UTF8
  $text
}
function Listed([string]$file) { @((Get-Content -Raw -Encoding UTF8 $file | ConvertFrom-Json).windows | Where-Object { $_ }) }

# ---- a Windows on which nothing of the levels is set, with every app they could remove --------------------------------------------------------------------------------------------
$ids = @(($levels.presets | Where-Object { $_.id -like 'maximum-performance' -or $_.id -like 'recommended-gaming' }).operations | Where-Object { $catalog[$_] -and -not $catalog[$_].appx } | Sort-Object -Unique)
foreach ($i in $ids) { foreach ($r in @($catalog[$i].registry | Where-Object { $_ -and -not $_.setBits -and -not $_.clearBits -and $_.type -eq 'dword' })) {
  $key = "$(if ($r.hive -eq 'HKCU') { 'HKCU:' } else { 'HKLM:' })\$($r.path)"
  if (Registry-Set $r) { if (-not (Test-Path -LiteralPath $key)) { New-Item -Force $key | Out-Null }; Set-ItemProperty -LiteralPath $key -Name $r.name -Value $(if ("$($r.value)" -eq '0') { 1 } else { 0 }) -Type DWord -ErrorAction SilentlyContinue } } }
Give
$start = Here
Check 'every app the levels remove by themselves is installed, with two promoted ones and one of the user''s own' ($start.Count -eq $all.Count) "$($start.Count): $(Names $start)"
$clean = States $ids; $cleanRaw = Raw-Of; Info 'settings of the two levels that are in place before anything is restored' "$(@($clean.Values | Where-Object { $_ -eq 'yes' }).Count) of $($ids.Count): $((@($clean.GetEnumerator() | Where-Object { $_.Value -eq 'yes' } | ForEach-Object { $_.Key })) -join ', ')"

# One file restored by one version: the apps before and after, what was set, a second run, and Undo.
function Restore([string]$exe, [string]$who, [string]$name, [string]$file) {
  $tag = "$who, $name"; $slug = "$who-$name" -replace '[^A-Za-z0-9]+', '-'; $before = Here; $was = States $ids; $raw = Raw-Of; $records = (Records).Count
  $preview = Mesura $exe "$slug-preview" @('profile', 'run', '--in', $file)
  Check "[$tag] the preview opens the file and changes nothing" ($script:exit -eq 0 -and (Text-Of (States $ids)) -eq (Text-Of $was) -and -not (Differs $raw (Raw-Of)) -and ((Here) -join '|') -eq ($before -join '|') -and (Records).Count -eq $records) "exit $($script:exit)"
  $null = Mesura $exe "$slug-run" @('profile', 'run', '--in', $file, '--apply'); $code = $script:exit
  $after = Here; $now = States $ids; $gone = @($before | Where-Object { $after -notcontains $_ })
  "before ($($before.Count)): $($before -join ', ')`r`nafter ($($after.Count)): $($after -join ', ')`r`ngone ($($gone.Count)): $($gone -join ', ')" | Set-Content "C:\Host\out\apps-$slug.txt" -Encoding UTF8
  $set = @($ids | Where-Object { $was[$_] -ne 'yes' -and $now[$_] -eq 'yes' })
  ($ids | ForEach-Object { "{0,-45} before {1,-20} after {2}" -f $_, $was[$_], $now[$_] }) | Set-Content "C:\Host\out\settings-$slug.txt" -Encoding UTF8
  $run = if ((Records).Count -gt $records) { (Records)[-1].Directory.Name } else { '' }
  [pscustomobject]@{ Tag = $tag; Slug = $slug; Exe = $exe; File = $file; Was = $was; Raw = $raw; Changed = @(Compare-Object @($raw) @(Raw-Of)).Count; Now = $now; Set = $set; Gone = $gone; Before = $before; After = $after; Code = $code; Run = $run }
}
function No-App-Gone($r) { Check "[$($r.Tag)] no app was removed" ($r.Before.Count -eq $all.Count -and $r.Gone.Count -eq 0 -and ($r.After -join '|') -eq ($r.Before -join '|')) "before $($r.Before.Count) of $($all.Count), after $($r.After.Count), gone: $(Names $r.Gone)" }
function Set-Again-And-Undone($r) {
  $null = Mesura $r.Exe "$($r.Slug)-run-again" @('profile', 'run', '--in', $r.File, '--apply'); $again = $script:exit
  $changed = if ((Records).Count -gt 0 -and (Records)[-1].Directory.Name -ne $r.Run) { @((Get-Content -Raw -Encoding UTF8 (Records)[-1].FullName | ConvertFrom-Json).windows | ForEach-Object { $_.changes } | Where-Object { $_ }).Count } else { 0 }
  Check "[$($r.Tag)] restored a second time it changes nothing more" ($again -eq 0 -and (Text-Of (States $ids)) -eq (Text-Of $r.Now) -and ((Here) -join '|') -eq ($r.After -join '|') -and $changed -eq 0) "exit $again, $changed changes recorded"
  $null = Mesura $r.Exe "$($r.Slug)-undo" @('windows', 'revert', '--run', $r.Run, '--apply')
  $back = States $ids; $not = @($ids | Where-Object { $back[$_] -ne $r.Was[$_] }) + @(Differs $r.Raw (Raw-Of) | Where-Object { $_ })
  Check "[$($r.Tag)] Undo puts every value back and touches no app" ($r.Run -and $not.Count -eq 0 -and ((Here) -join '|') -eq ($r.After -join '|')) $(if ($not) { "not back: $($not -join ', ')" } else { "$($r.Set.Count) settings" })
}

$results = @{}
foreach ($level in @(@('Reference', $reference), @('Maximum performance', $maximum))) {
  foreach ($who in @(@($cli, 'this build'), @($oldCli, '1.0.0'))) {
    $r = Restore $who[0] $who[1] $level[0] $level[1]; $results["$($who[1])|$($level[0])"] = $r
    No-App-Gone $r
    Check "[$($r.Tag)] the level's settings are restored" ($r.Set.Count -ge 10 -and $r.Changed -ge 10) "$($r.Set.Count) settings changed to what the level wants, exit $($r.Code)"
    Set-Again-And-Undone $r
    Give
  }
  $new = $results["this build|$($level[0])"]; $old = $results["1.0.0|$($level[0])"]; $listed = Listed $level[1]
  # Known limit: 1.0.0 takes a Balanced Mesura that is listed by itself for a plan of two-die X3D processors and leaves it out on any other PC, and the USB value comes with that plan. Nothing else may be missing.
  $missing = @($new.Set | Where-Object { $old.Set -notcontains $_ } | Sort-Object); $expected = if ($level[0] -eq 'Reference') { @('power.mesura-balanced-plan', 'power.usb-keep-awake') } else { @() }
  Check "[$($level[0])] 1.0.0 restores the settings this build does, but for $(if ($expected) { $expected -join ' and ' } else { 'none' })" (($missing -join '|') -eq ($expected -join '|')) "missing: $(if ($missing) { $missing -join ', ' } else { 'none' })"
  Check "[$($level[0])] of the two levels' default settings, 1.0.0 sets none this build doesn't" (@($old.Set | Where-Object { $new.Set -notcontains $_ }).Count -eq 0) (@($old.Set | Where-Object { $new.Set -notcontains $_ }) -join ', ')
  Info "[$($level[0])] in the file and no way to read it here" (@($listed | Where-Object { $new.Now[$_] -eq "can't be read here" }) -join ', ')
  Info "[$($level[0])] listed in the file and in place after neither" $(if ($d = @($listed | Where-Object { $new.Now[$_] -eq 'no' -and $old.Now[$_] -eq 'no' })) { ($d | ForEach-Object { "$_ ($($new.Now[$_]))" }) -join ', ' } else { 'nothing' })
}

# ---- this build: the one app that was removed on the first PC, only when it is asked for ----------------------------------------------------------------------------------------
if (-not (Test-Path 'C:\Host\packages\break-on-purpose.txt')) {
  $before = Here; $was = States $ids; $raw = Raw-Of
  $null = Mesura $cli 'confirmed' @('profile', 'run', '--in', $maximum, '--apply', '--remove-app', $solitaire); $run = (Records)[-1].Directory.Name
  $rest = @($before | Where-Object { $_ -ne $solitaire })
  Check '[this build, Maximum performance] with --remove-app only that app goes' (((Here) -join '|') -eq ($rest -join '|')) "gone: $(Names @($before | Where-Object { (Here) -notcontains $_ }))"
  Keep-Copy $solitaire; $null = Mesura $cli 'confirmed-undo' @('windows', 'revert', '--run', $run, '--apply')
  Check '[this build, Maximum performance] Undo brings it back with every setting as it was' (((Here) -join '|') -eq ($before -join '|') -and (Text-Of (States $ids)) -eq (Text-Of $was) -and -not (Differs $raw (Raw-Of))) "$(Differs $raw (Raw-Of)) $(Names (Here))"
  Give
}

# ---- the old format: harmless here, not in 1.0.0 -------------------------------------------------------------------------------------------------------------------------------
$r = Restore $cli 'this build' 'old format' $oldFormat; No-App-Gone $r
Check '[this build, old format] the level is restored as from the new file' (-not (Compare-Object @($r.Set) @($results['this build|Maximum performance'].Set))) "$($r.Set.Count) settings"
Set-Again-And-Undone $r; Give
$r = Restore $oldCli '1.0.0' 'old format' $oldFormat
Check '[1.0.0, old format] the danger is real and this comparison sees it: 1.0.0 removes apps nobody chose' ($r.Gone.Count -ge 10) "gone $($r.Gone.Count): $(Names $r.Gone)"
Info '[1.0.0, old format] left' (Names $r.After)
foreach ($p in $r.Gone) { Keep-Copy $p }; $null = Mesura $oldCli 'old-format-undo' @('windows', 'revert', '--run', $r.Run, '--apply'); Give
Check 'Windows is as at the start before the window is tried' ((Text-Of (States $ids)) -eq (Text-Of $clean) -and -not (Differs $cleanRaw (Raw-Of)) -and ((Here) -join '|') -eq ($start -join '|')) "$((Here).Count) apps, $(@((States $ids).Values | Where-Object { $_ -eq 'yes' }).Count) settings in place $(Differs $cleanRaw (Raw-Of))"

# ---- the window -----------------------------------------------------------------------------------------------------------------------------------------------------------------
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$A = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]
$invoke = [System.Windows.Automation.InvokePattern]::Pattern; $settings = Join-Path $data 'Setup\app-settings.json'
function Prop($p, $v) { New-Object System.Windows.Automation.PropertyCondition($p, $v) }
function Shot([string]$name) {   # a picture is for the reader; without a screen (the host's display is off) the checks go on
  try { $r = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = New-Object Drawing.Bitmap $r.Width, $r.Height; $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen(0, 0, 0, 0, $bmp.Size); $bmp.Save("C:\Host\out\$name.png"); $g.Dispose(); $bmp.Dispose() } catch { Info "no picture $name" $_.Exception.Message }
}
function Find([string]$name, $type) { @($root.FindAll($TS::Descendants, (Prop $A::NameProperty $name))) | Where-Object { $_.Current.ControlType -eq $type } | Select-Object -Last 1 }
function Wait-Enabled([string[]]$names, [int]$seconds) { $dl = (Get-Date).AddSeconds($seconds); do { foreach ($n in $names) { $b = Find $n $CT::Button; if ($b -and $b.Current.IsEnabled) { return $b } }; Start-Sleep 1 } while ((Get-Date) -lt $dl); throw "no enabled button named $($names -join ' or ')" }
function Texts($e) { @($e.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::Text)) | ForEach-Object { $_.Current.Name }) }
function Dialog {
  for ($t = 0; $t -lt 60; $t++) {
    $d = @($root.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::Window))) | Select-Object -First 1
    if (-not $d) { $d = @($A::RootElement.FindAll($TS::Children, (Prop $A::ProcessIdProperty $proc.Id))) | Where-Object { $_.Current.NativeWindowHandle -ne 0 -and $_.Current.NativeWindowHandle -ne $proc.MainWindowHandle.ToInt32() } | Select-Object -First 1 }
    if ($d) { return $d }; Start-Sleep -Milliseconds 300
  }
  throw 'no dialog appeared'
}
# Opens the window on Backups. The setup stands under Recent PC setups, so no file dialog has to be driven to open it; the level is the one Optimization remembers.
function Open-Backups([string]$exe, [string]$language, [string]$file, [string]$level) {
  $prefs = if (Test-Path $settings) { Get-Content -Raw -Encoding UTF8 $settings | ConvertFrom-Json } else { [pscustomobject]@{} }
  $prefs | Add-Member -Force Language $language; $prefs | Add-Member -Force Outcome $level
  $prefs | Add-Member -Force RecentProfiles @(if ($file) { @{ Path = $file; Name = 'my-pc'; LastUsedUtc = '2026-12-24T09:00:00Z'; Action = 'Saved' } })
  New-Item -ItemType Directory -Force (Split-Path $settings) | Out-Null; [IO.File]::WriteAllText($settings, ($prefs | ConvertTo-Json -Depth 12), $utf8)
  $script:words = Get-Content -Raw -Encoding UTF8 "C:\Host\packages\$language.json" | ConvertFrom-Json
  $script:proc = Start-Process $exe -ArgumentList '--no-elevate' -PassThru
  $dl = (Get-Date).AddSeconds(60); while ($proc.MainWindowHandle -eq 0 -and (Get-Date) -lt $dl) { Start-Sleep -Milliseconds 400; $proc.Refresh() }
  Start-Sleep 8; $script:root = $A::FromHandle($proc.MainWindowHandle)
  $more = @($root.FindAll($TS::Descendants, (Prop $A::NameProperty $words.'Nav.More'))) | Where-Object { $_.GetCurrentPropertyValue($A::IsTogglePatternAvailableProperty) } | Select-Object -First 1
  $more.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -Milliseconds 800
  $nav = @($A::RootElement.FindAll($TS::Descendants, (Prop $A::NameProperty $words.'Nav.Backups'))) | Where-Object { $_.Current.ControlType -eq $CT::RadioButton } | Select-Object -First 1
  $nav.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep 3
  if ($file) { (Find $words.'Profiles.OpenRecent' $CT::Button).GetCurrentPattern($invoke).Invoke() }
}
function Close-Window { if ($script:proc -and -not $proc.HasExited) { Stop-Process -Id $proc.Id -Force; Start-Sleep 3 } }

foreach ($language in 'en', 'ru') {
  try {
    Open-Backups $appExe $language $maximum ''
    $outcome = $words.'Profiles.SavedOutcome' -replace '\{0\}', $(if ($language -eq 'ru') { 'Максимальная производительность' } else { 'Maximum performance' }); $dl = (Get-Date).AddSeconds(90)
    do { Start-Sleep 1; $lines = @(Texts $root | Where-Object { $_ -match [regex]::Escape($outcome) }) } while ($lines.Count -eq 0 -and (Get-Date) -lt $dl)
    Start-Sleep 2; Shot "window-$language"
    Check "[window, $language] the setup is named by its level, and the level's own settings aren't counted beside it" ($lines.Count -gt 0 -and @($lines | Where-Object { $_ -match "$([regex]::Escape($outcome)) \+ " }).Count -eq 0) ($lines -join ' | ')
  } catch { Say "FAIL  [window, $language] the test stopped: $($_.Exception.Message)"; Shot "window-$language-stopped" }
  finally { Close-Window }
}

# ---- the way a user goes: a level applied on this Windows, "Save this PC" in the window, everything undone, and the saved file run from the window of this build and of 1.0.0 ---------
$oldExe = Join-Path (Split-Path (Split-Path $oldCli)) 'Mesura.exe'; Info "the published window: $((Get-Item $oldExe).VersionInfo.ProductVersion)" (Get-FileHash $oldExe).Hash
function Run-In-Window([string]$exe, [string]$cliOf, [string]$who, [string]$name, [string]$file) {
  $tag = "window of $who, saved $name"; $slug = "window-$who-$name" -replace '[^A-Za-z0-9]+', '-'; $before = Here; $was = States $ids; $raw = Raw-Of; $records = (Records).Count
  Open-Backups $exe 'en' $file ''
  $button = Wait-Enabled @($words.'Profiles.Run', $words.'Profiles.RunAgain') 120; Shot "$slug-preview"
  Check "[$tag] opening the file changes nothing" ((Text-Of (States $ids)) -eq (Text-Of $was) -and -not (Differs $raw (Raw-Of)) -and ((Here) -join '|') -eq ($before -join '|') -and (Records).Count -eq $records)
  $button.GetCurrentPattern($invoke).Invoke(); $d = Dialog; Shot "$slug-confirm"; (Texts $d) | Set-Content "C:\Host\out\$slug-confirm.txt" -Encoding UTF8
  (@($d.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::Button))) | Where-Object { $_.Current.Name -eq $words.'Profiles.Run' } | Select-Object -First 1).GetCurrentPattern($invoke).Invoke()
  $dl = (Get-Date).AddSeconds(420); while ((Records).Count -eq $records -and (Get-Date) -lt $dl) { Start-Sleep 2 }
  Start-Sleep 5; Shot "$slug-after"; Close-Window
  $after = Here; $now = States $ids; $gone = @($before | Where-Object { $after -notcontains $_ })
  "before ($($before.Count)): $($before -join ', ')`r`nafter ($($after.Count)): $($after -join ', ')`r`ngone ($($gone.Count)): $($gone -join ', ')" | Set-Content "C:\Host\out\apps-$slug.txt" -Encoding UTF8
  ($ids | ForEach-Object { "{0,-45} before {1,-20} after {2}" -f $_, $was[$_], $now[$_] }) | Set-Content "C:\Host\out\settings-$slug.txt" -Encoding UTF8
  $r = [pscustomobject]@{ Tag = $tag; Gone = $gone; Before = $before; After = $after; Set = @($ids | Where-Object { $was[$_] -ne 'yes' -and $now[$_] -eq 'yes' }) }
  $changed = @(Compare-Object @($raw) @(Raw-Of)).Count   # the comparison of values below must see this run, or it proves nothing about Undo
  Check "[$tag] the run is recorded and changed values" ((Records).Count -eq $records + 1 -and $changed -ge 10) "$((Records).Count - $records) more, $changed values differ"
  No-App-Gone $r
  $null = Mesura $cliOf "$slug-undo" @('windows', 'revert', '--run', (Records)[-1].Directory.Name, '--apply')
  Check "[$tag] Undo puts every value back" ((Text-Of (States $ids)) -eq (Text-Of $was) -and -not (Differs $raw (Raw-Of))) "$($r.Set.Count) settings $(Differs $raw (Raw-Of))"
  Give; $r
}
$byApp = @($catalog.Values | Where-Object { $_.appx } | ForEach-Object { $_.id })
foreach ($level in @(@('Reference', 'recommended-gaming'), @('Maximum performance', 'maximum-performance'))) {
  try {
    $before = Here; $was = States $ids; $raw = Raw-Of; $file = "$setups\saved-$($level[1]).profile.json"
    $null = Mesura $cli "first-pc-$($level[1])" @('windows', 'apply', '--preset', $level[1], '--apply'); $run = (Records)[-1].Directory.Name
    $removed = @($before | Where-Object { (Here) -notcontains $_ }); $then = States $ids; $inPlace = @($ids | Where-Object { $was[$_] -ne 'yes' -and $then[$_] -eq 'yes' })
    Open-Backups $appExe 'en' '' $level[1]
    (Wait-Enabled @($words.'Profiles.Save') 60).GetCurrentPattern($invoke).Invoke()
    $as = Wait-Enabled @($words.'Profiles.SaveAs') 180; Shot "saving-$($level[1])"; $as.GetCurrentPattern($invoke).Invoke()
    $d = Dialog; Start-Sleep 2
    # the dialog opens with its file name selected: typed over, as a user would
    [System.Windows.Forms.SendKeys]::SendWait($file); Start-Sleep 1; Shot "saving-$($level[1])-name"; [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
    $dl = (Get-Date).AddSeconds(60); while (-not (Test-Path $file) -and (Get-Date) -lt $dl) { Start-Sleep 1 }; Start-Sleep 2; Shot "saved-$($level[1])"; Close-Window
    Copy-Item $file 'C:\Host\out'; $saved = Get-Content -Raw -Encoding UTF8 $file | ConvertFrom-Json; $listed = Listed $file
    Info "[saved $($level[0])] what the window wrote" "levels: $(if ($saved.levels) { $saved.levels -join ', ' } else { 'none (not wholly in place in this Windows)' }); $($listed.Count) settings; removed apps: $(@($saved.removedApps | Where-Object { $_ }).Count)"
    Check "[saved $($level[0])] no entry that removes an app is listed" ($listed.Count -ge 10 -and @($listed | Where-Object { $byApp -contains $_ }).Count -eq 0) "$($listed.Count) settings listed"
    if ($saved.levels) { Check "[saved $($level[0])] the level is named where 1.0.0 doesn't look" (-not $saved.windowsPresets -and @($saved.levels) -contains $level[1]) } else { Info "[saved $($level[0])] NOT MEASURED: where the window writes a level's name, because this file names none (LevelInSetupFileTests, LevelTransferTests)" }
    $due = if ($level[1] -eq 'maximum-performance') { $byLevel.Count } else { 0 }
    Check "[saved $($level[0])] the removed apps are named exactly" ($removed.Count -eq $due -and ((@($saved.removedApps | Where-Object { $_ }) | Sort-Object) -join '|') -eq (($removed | Sort-Object) -join '|')) "$($removed.Count) of $($due): $(Names $removed)"
    foreach ($p in $removed) { Keep-Copy $p }; $null = Mesura $cli "first-pc-$($level[1])-undo" @('windows', 'revert', '--run', $run, '--apply'); Give
    Check "[saved $($level[0])] Windows is as before, with every app, before the file is run" ((Text-Of (States $ids)) -eq (Text-Of $was) -and -not (Differs $raw (Raw-Of)) -and ((Here) -join '|') -eq ($before -join '|')) "$((Here).Count) apps $(Differs $raw (Raw-Of))"
    if (Test-Path 'C:\Host\packages\break-on-purpose.txt') { Copy-Item $oldFormat $file -Force }
    $new = Run-In-Window $appExe $cli 'this build' $level[0] $file; $old = Run-In-Window $oldExe $oldCli '1.0.0' $level[0] $file
    # An entry that only puts a Windows default back isn't saved by itself (SetupProfile.AtWindowsDefault), so a repair of the first PC doesn't travel.
    $lost = @($inPlace | Where-Object { $new.Set -notcontains $_ -and $catalog[$_].category -ne 'Restore Windows defaults' }); $repairs = @($inPlace | Where-Object { $new.Set -notcontains $_ -and $catalog[$_].category -eq 'Restore Windows defaults' })
    Check "[saved $($level[0])] this build puts in place again what the run had put in place on the first PC, but for Windows defaults" ($inPlace.Count -ge 10 -and $lost.Count -eq 0) "$($inPlace.Count) on the first PC, $($new.Set.Count) restored; missing: $(if ($lost) { $lost -join ', ' } else { 'none' }); Windows defaults that aren't saved: $(if ($repairs) { $repairs -join ', ' } else { 'none' })"
    # The USB value is in the file by itself when the first PC's history names it, so 1.0.0 may set it even where it leaves the plan out.
    $missing = @($new.Set | Where-Object { $old.Set -notcontains $_ } | Sort-Object); $plan = if ($level[1] -eq 'recommended-gaming') { 'power.mesura-balanced-plan' } else { '' }
    Check "[saved $($level[0])] the window of 1.0.0 restores what this build does, but for $(if ($plan) { "$plan and, at most, power.usb-keep-awake" } else { 'none' })" ($old.Set.Count -ge 10 -and (@($missing | Where-Object { $_ -ne 'power.usb-keep-awake' -or -not $plan }) -join '|') -eq $plan) "$($new.Set.Count) and $($old.Set.Count) settings, missing: $(if ($missing) { $missing -join ', ' } else { 'none' })"
  } catch { Say "FAIL  [saved $($level[0])] the test stopped: $($_.Exception.Message) $($_.InvocationInfo.PositionMessage -replace '\s+', ' ')"; Shot "saved-$($level[1])-stopped"; Close-Window; Give }
}
Info 'stand-ins present at the end (the test puts removed ones back after each run, so this says nothing about Mesura)' "$((Here).Count) of $($start.Count)"
Say 'NOT COVERED: a file with a level''s name saved by the window itself (no level counts as wholly in place here), the real Store apps, a second physical PC, settings this Windows has no hardware for (they are named above and in settings-*.txt).'
Say "== done $(Get-Date -Format s)"
