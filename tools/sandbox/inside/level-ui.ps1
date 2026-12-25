# Inside Windows Sandbox: a whole level's way from one PC to another, through the windows only. Two runs, like backup-roundtrip:
#   first   (no C:\Host\carry)  this build's window: Optimization, Maximum performance, Apply, Start setup; then Backups, Save this PC, Save to file, and the file dialog. The file is read as it was written.
#   second  (-Carry <first>\carry)  a clean Windows with 22 stand-in apps: the window of the unchanged, published 1.0.0 opens that file with its file dialog and runs it; then this build's window does the same;
#           last, the control: the same file with the level's name where candidate 794250d wrote it must make 1.0.0 remove apps, or "no app is gone" means nothing.
# What the test does without the window, and says so in the report: it prepares each Windows, reads the results with Windows' own tools, and puts Windows back between two runs with the command line.
# A Windows Sandbox names no disk and calls its adapter virtual, so Mesura can't judge seven hardware settings and, rightly, no level counts as in place. The first run gives it a Windows
# that answers: Windows' own storage driver (spaceport, off in a Sandbox) is started and an empty virtual disk attached, so Windows itself names a physical disk; and the adapter gets another display name,
# the one thing made up here. Mesura itself is not touched.
# Packages: as for level-files (packages.json: cli, old; windows.catalog.json, en.json, level-files\*.json). Helpers come from level-files.ps1, so both scenarios read Windows the same way.
. 'C:\Host\tools\sandbox\inside\common.ps1'
. 'C:\Host\tools\sandbox\inside\stand-in-apps.ps1'
$ErrorActionPreference = 'Continue'
$second = Test-Path 'C:\Host\carry'
Say "== level-ui, $(if ($second) { 'second Windows' } else { 'first Windows' }) $(Get-Date -Format s) on $([Environment]::OSVersion.Version) (admin: $(Is-Admin))"
$cli = Join-Path 'C:\Host\packages' $packages.cli; $appExe = Join-Path (Split-Path (Split-Path $cli)) 'Mesura.exe'
$oldCli = Join-Path 'C:\Host\packages' $packages.old; $oldExe = Join-Path (Split-Path (Split-Path $oldCli)) 'Mesura.exe'
foreach ($f in $appExe, $oldExe) { Info "window: $((Get-Item $f).VersionInfo.ProductVersion)" (Get-FileHash $f).Hash }
$history = Join-Path $data 'Setup\history'; $words = Get-Content -Raw -Encoding UTF8 'C:\Host\packages\en.json' | ConvertFrom-Json
$json = [IO.File]::ReadAllText('C:\Host\packages\windows.catalog.json'); $json = [regex]::Replace($json, '(?m)^\s*//.*$', ''); $json = [regex]::Replace($json, ',(\s*[}\]])', '$1')
$catalog = @{}; $levels = $json | ConvertFrom-Json; foreach ($o in $levels.operations) { $catalog[$o.id] = $o }
$maximumIds = @(($levels.presets | Where-Object { $_.id -eq 'maximum-performance' }).operations); $byApp = @($catalog.Values | Where-Object { $_.appx } | ForEach-Object { $_.id })
$byLevel = @($maximumIds | ForEach-Object { $catalog[$_].appx } | Where-Object { $_ } | ForEach-Object { if ($_ -is [string]) { $_ } else { $_.name } })
$all = @($byLevel + '4DF9E0F8.Netflix' + 'SpotifyAB.SpotifyMusic' + 'Contoso.MyOwnApp' | Sort-Object -Unique)
$ids = @($maximumIds | Where-Object { $catalog[$_] -and -not $catalog[$_].appx } | Sort-Object -Unique)

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$A = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]; $script:scheme = ''
$invoke = [System.Windows.Automation.InvokePattern]::Pattern; $select = [System.Windows.Automation.SelectionItemPattern]::Pattern; $toggle = [System.Windows.Automation.TogglePattern]::Pattern
$helpers = [System.Management.Automation.Language.Parser]::ParseFile('C:\Host\tools\sandbox\inside\level-files.ps1', [ref]$null, [ref]$null)
foreach ($name in 'Here', 'Give', 'Keep-Copy', 'Names', 'Registry-Set', 'Power-Set', 'State-Of', 'States', 'Raw-Of', 'Differs', 'Records', 'Prop', 'Shot', 'Find', 'Wait-Enabled', 'Texts', 'Dialog', 'Close-Window') {
  $f = $helpers.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name }, $true)
  if (-not $f) { throw "level-files.ps1 has no function $name" }
  . ([scriptblock]::Create($f.Extent.Text))
}
function Every-App { @(Get-AppxPackage | ForEach-Object { $_.PackageFullName } | Sort-Object) }   # every package of this user, not only the stand-ins
function Wait-Find([string]$name, $type, [int]$seconds = 60) { $dl = (Get-Date).AddSeconds($seconds); do { if ($e = Find $name $type) { return $e }; Start-Sleep -Milliseconds 300 } while ((Get-Date) -lt $dl); throw "nothing named '$name' ($($type.ProgrammaticName))" }
function Step([string]$text) { Info "[window] $text" }
function Start-Window([string]$exe) {
  $script:proc = Start-Process $exe -ArgumentList '--no-elevate' -PassThru; $dl = (Get-Date).AddSeconds(60)
  while ($proc.MainWindowHandle -eq 0 -and (Get-Date) -lt $dl) { Start-Sleep -Milliseconds 300; $proc.Refresh() }
  Start-Sleep 2; $script:root = $A::FromHandle($proc.MainWindowHandle); $null = Wait-Find $words.'Nav.Optimize' $CT::RadioButton
}
function Go-Backups {
  for ($n = 0; $n -lt 5; $n++) {   # the menu closes by itself when something takes the focus: opened again then
    $more = @($root.FindAll($TS::Descendants, (Prop $A::NameProperty $words.'Nav.More'))) | Where-Object { $_.GetCurrentPropertyValue($A::IsTogglePatternAvailableProperty) } | Select-Object -First 1
    if ($more) { $more.GetCurrentPattern($toggle).Toggle(); Start-Sleep 1 }
    $nav = @($A::RootElement.FindAll($TS::Descendants, (Prop $A::NameProperty $words.'Nav.Backups'))) | Where-Object { $_.Current.ControlType -eq $CT::RadioButton } | Select-Object -First 1
    if ($nav) { $nav.GetCurrentPattern($select).Select(); Start-Sleep 2; return }
  }
  throw 'the menu with Backups did not open'
}
# Windows' own file dialog: its file name box and its Open or Save button get the messages a click and typing end in. Typed keys go to whatever window has the focus (2026-12-25: a battery notice took
# it and the name went elsewhere), and UI Automation does not list the box or the buttons of this dialog here, although they are on the screen.
Add-Type -TypeDefinition @"
using System; using System.Text; using System.Runtime.InteropServices;
public static class FileDialogWindow {
  delegate bool Each(IntPtr h, IntPtr p);
  [DllImport("user32.dll")] static extern bool EnumWindows(Each f, IntPtr p);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, Each f, IntPtr p);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, StringBuilder l);
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
  static string Class(IntPtr h) { var s = new StringBuilder(64); GetClassName(h, s, 64); return s.ToString(); }
  public static string Text(IntPtr h) { var s = new StringBuilder(1024); SendMessage(h, 0x000D, (IntPtr)1024, s); return s.ToString(); }
  public static IntPtr Of(int pid) { var r = IntPtr.Zero; EnumWindows((h, p) => { uint o; GetWindowThreadProcessId(h, out o); if (o == pid && IsWindowVisible(h) && Class(h) == "#32770") { r = h; return false; } return true; }, IntPtr.Zero); return r; }
  public static IntPtr Button(IntPtr d) { return Child(d, h => Class(h) == "Button" && GetDlgCtrlID(h) == 1); }
  public static IntPtr NameBox(IntPtr d) { return Child(d, h => Class(h) == "Edit" && Class(GetParent(h)) == "ComboBox"); }
  static IntPtr Child(IntPtr d, Func<IntPtr, bool> is_) { var r = IntPtr.Zero; EnumChildWindows(d, (h, p) => { if (IsWindowVisible(h) && is_(h)) { r = h; return false; } return true; }, IntPtr.Zero); return r; }
  // character by character, as typing arrives: a text put there whole is shown but the Save dialog goes on with its own name
  public static void Fill(IntPtr h, string s) { SendMessage(h, 0x00B1, IntPtr.Zero, (IntPtr)(-1)); foreach (var c in s) SendMessage(h, 0x0102, (IntPtr)c, (IntPtr)1); }
  public static void Press(IntPtr h) { PostMessage(h, 0x00F5, IntPtr.Zero, IntPtr.Zero); }
}
"@
function Answer-FileDialog([string]$file, [string]$picture) {
  $dl = (Get-Date).AddSeconds(30); $W = [FileDialogWindow]
  do { Start-Sleep 1; $d = $W::Of($proc.Id); $box = $W::NameBox($d); $go = $W::Button($d) } while (($d -eq 0 -or $box -eq 0 -or $go -eq 0) -and (Get-Date) -lt $dl)
  if ($d -eq 0 -or $box -eq 0 -or $go -eq 0) { Shot "$picture-not-ready"; throw "the file dialog is not ready: dialog $d, name box $box, button $go" }
  Start-Sleep 1; $W::Fill($box, $file); Start-Sleep 1; Shot $picture
  if ($W::Text($box) -ne $file) { throw "the file dialog holds '$($W::Text($box))'" }
  $W::Press($go); $dl = (Get-Date).AddSeconds(20); while ($W::Of($proc.Id) -eq $d -and (Get-Date) -lt $dl) { Start-Sleep -Milliseconds 300 }
  if ($W::Of($proc.Id) -eq $d) { Shot "$picture-still-open"; throw 'the file dialog did not close' }
}
function Wait-Record([int]$before, [int]$seconds) { $dl = (Get-Date).AddSeconds($seconds); while ((Records).Count -le $before -and (Get-Date) -lt $dl) { Start-Sleep 2 }; Start-Sleep 5 }

if (-not $second) {
  # ---- the first PC ---------------------------------------------------------------------------------------------------------------------------------------------------------------
  sc.exe config spaceport start= demand | Out-Null; sc.exe start spaceport | Out-Null; Restart-Service smphost -Force -ErrorAction SilentlyContinue
  "create vdisk file=C:\disk.vhdx maximum=64 type=expandable`r`nselect vdisk file=C:\disk.vhdx`r`nattach vdisk" | Set-Content C:\disk.txt -Encoding ASCII; diskpart /s C:\disk.txt | Out-Null
  $dl = (Get-Date).AddSeconds(30); do { Start-Sleep 1; $disks = @(Get-CimInstance -Namespace root\Microsoft\Windows\Storage -ClassName MSFT_PhysicalDisk -ErrorAction SilentlyContinue) } while (-not $disks -and (Get-Date) -lt $dl)
  Info 'Windows names these physical disks' (($disks | ForEach-Object { "$($_.FriendlyName), bus $($_.BusType)" }) -join '; ')
  $adapter = Get-CimInstance -Namespace root\StandardCimv2 -ClassName MSFT_NetAdapter | Select-Object -First 1
  Set-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Enum\$($adapter.PnPDeviceID)" -Name FriendlyName -Value 'Contoso Ethernet Controller'; Get-NetAdapter | Restart-NetAdapter; Start-Sleep 6
  $plan = (RunCli $cli @('windows', 'plan', '--profile', 'maximum-performance')) -split "`r?`n"; $plan | Set-Content 'C:\Host\out\plan.txt' -Encoding UTF8
  $cantTell = @($plan | Where-Object { $_ -match '\sCantTell\s' }); $notHere = @($plan | Where-Object { $_ -match '^\s*(\S+)\s+Unsupported\s' } | ForEach-Object { ($_.Trim() -split '\s+')[0] })
  Check 'prepared: Mesura can judge the hardware behind every setting of the level (a virtual disk attached, the adapter renamed)' ($cantTell.Count -eq 0 -and $notHere.Count -gt 0) "can't tell $($cantTell.Count), not for this PC $($notHere.Count): $($notHere -join ', ')"
  # A setting of the level the plan doesn't name at all must be one this build says it holds back until its write is checked on real hardware; anything else missing is a finding.
  $unnamed = @($ids | Where-Object { $id = $_; -not ($plan | Where-Object { $_ -match "\s$([regex]::Escape($id))\s" }) })
  $heldBack = @($unnamed | Where-Object { (RunCli $cli @('windows', 'show', '--id', $_)) -match 'is held back in this build' })
  Check 'every setting of the level is in the plan, or this build says it is held back' ($unnamed.Count -eq $heldBack.Count) "held back: $($heldBack -join ', '); unexplained: $(@($unnamed | Where-Object { $heldBack -notcontains $_ }) -join ', ')"
  Give; $before = Here; Check 'every stand-in app is installed' ($before.Count -eq $all.Count) "$($before.Count)"
  try {
    Start-Window $appExe
    (Wait-Find $words.'Nav.Optimize' $CT::RadioButton).GetCurrentPattern($select).Select(); Step 'Optimization opened'
    $card = Wait-Find 'Maximum performance' $CT::RadioButton 90; $card.GetCurrentPattern($select).Select(); Start-Sleep 3
    Check '[window] Maximum performance is the chosen level' ($card.GetCurrentPattern($select).Current.IsSelected)
    $apply = Wait-Enabled @($words.'Setup.Review') 120
    foreach ($section in 'Setup.Section.Runtimes', 'Setup.Section.Apps') {   # nothing is downloaded: only the level's step stays on
      $switch = Find $words.$section $CT::CheckBox
      if ($switch -and "$($switch.GetCurrentPattern($toggle).Current.ToggleState)" -eq 'On') { $switch.GetCurrentPattern($toggle).Toggle(); Step "the step '$($words.$section)' switched off" }
    }
    Start-Sleep 1; Shot '1-optimization'; $records = (Records).Count
    $apply.GetCurrentPattern($invoke).Invoke(); $d = Dialog; Shot '2-confirm'; $said = Texts $d; $said | Set-Content 'C:\Host\out\confirm-first.txt' -Encoding UTF8
    if (@($said | Where-Object { $_ -match 'Visual C\+\+|install ' }).Count) { throw "the question names more than Windows settings: $($said -join ' | ')" }
    (@($d.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::Button))) | Where-Object { $_.Current.Name -eq $words.'Setup.Apply' } | Select-Object -First 1).GetCurrentPattern($invoke).Invoke(); Step 'Apply, then Start setup'
    Wait-Record $records 420; Shot '3-applied'
    $removed = @($before | Where-Object { (Here) -notcontains $_ })
    Check '[window] the level was applied and recorded, and its 19 apps are gone here' ((Records).Count -gt $records -and $removed.Count -eq $byLevel.Count) "$((Records).Count - $records) record(s), $($removed.Count) apps: $(Names $removed)"
    Go-Backups; (Wait-Enabled @($words.'Profiles.Save') 60).GetCurrentPattern($invoke).Invoke(); Step 'Backups, Save this PC'
    $as = Wait-Enabled @($words.'Profiles.SaveAs') 180; Shot '4-before-saving'; (Texts $root) | Set-Content 'C:\Host\out\before-saving.txt' -Encoding UTF8
    $carry = 'C:\Host\out\carry'; New-Item -ItemType Directory -Force $carry, 'C:\setup' | Out-Null; $file = 'C:\setup\first-pc.profile.json'
    $as.GetCurrentPattern($invoke).Invoke(); Answer-FileDialog $file '5-file-dialog'; Step 'Save to file, the name given in the file dialog'
    $dl = (Get-Date).AddSeconds(60); while (-not (Test-Path $file) -and (Get-Date) -lt $dl) { Start-Sleep 1 }; Start-Sleep 2; Shot '6-saved'
    if (-not (Test-Path $file)) { throw 'the window wrote no file under the name given in the dialog' }
    Copy-Item 'C:\setup\*' $carry
    $saved = Get-Content -Raw -Encoding UTF8 $file | ConvertFrom-Json; $listed = @($saved.windows | Where-Object { $_ }); $now = States $ids
    Info 'the file' "$((Get-FileHash $file).Hash); fields: $(($saved.PSObject.Properties | ForEach-Object { $_.Name }) -join ', ')"
    Check '[file from the window] the level is named in "levels", and "windowsPresets", which 1.0.0 reads, is absent' ((@($saved.levels) -join '|') -eq 'maximum-performance' -and $saved.PSObject.Properties.Name -notcontains 'windowsPresets') "levels: $(@($saved.levels) -join ', ')"
    Check '[file from the window] no listed setting removes an app' ($listed.Count -ge 30 -and @($listed | Where-Object { $byApp -contains $_ }).Count -eq 0) "$($listed.Count) settings"
    Check '[file from the window] the removed apps are named exactly, in a list of their own' (((@($saved.removedApps) | Sort-Object) -join '|') -eq (($removed | Sort-Object) -join '|')) "$(@($saved.removedApps).Count)"
    $left = @($ids | Where-Object { $listed -notcontains $_ -and $notHere -notcontains $_ -and $heldBack -notcontains $_ }); $extra = @($listed | Where-Object { $ids -notcontains $_ -or $notHere -contains $_ -or $heldBack -contains $_ })
    Check '[file from the window] it lists every setting of the level that is for this PC and not held back, and no other' ($left.Count -eq 0 -and $extra.Count -eq 0) "left out: $($left -join ', '); extra: $($extra -join ', ')"
    Check '[file from the window] no listed setting reads otherwise with Windows'' own tools' (@($listed | Where-Object { $now[$_] -eq 'no' }).Count -eq 0) "not in place: $(@($listed | Where-Object { $now[$_] -eq 'no' }) -join ', '); can't be read here: $(@($listed | Where-Object { $now[$_] -eq "can't be read here" }) -join ', ')"
    $made = @((Get-Content -Raw -Encoding UTF8 'C:\Host\packages\level-files\maximum-performance.profile.json' | ConvertFrom-Json).windows)
    Info 'against the file the unit tests pin (made on a pretended PC with other hardware)' "only here: $(@($listed | Where-Object { $made -notcontains $_ }) -join ', '); only there: $(@($made | Where-Object { $listed -notcontains $_ }) -join ', ')"
  } catch { Say "FAIL  [first Windows] the test stopped: $($_.Exception.Message) $($_.InvocationInfo.PositionMessage -replace '\s+', ' ')"; Shot 'stopped' }
  finally { Close-Window }
  Say "== done $(Get-Date -Format s)"; return
}

# ---- the second PC: nothing prepared but the apps and values the level would change ----------------------------------------------------------------------------------------------------
$file = 'C:\setup\first-pc.profile.json'; New-Item -ItemType Directory -Force C:\setup | Out-Null; Copy-Item 'C:\Host\carry\*' C:\setup
Info 'the file saved by the window on the first Windows' (Get-FileHash $file).Hash; $listed = @((Get-Content -Raw -Encoding UTF8 $file | ConvertFrom-Json).windows)
foreach ($i in $ids) { foreach ($r in @($catalog[$i].registry | Where-Object { $_ -and -not $_.setBits -and -not $_.clearBits -and $_.type -eq 'dword' })) {
  $key = "$(if ($r.hive -eq 'HKCU') { 'HKCU:' } else { 'HKLM:' })\$($r.path)"
  if (Registry-Set $r) { if (-not (Test-Path -LiteralPath $key)) { New-Item -Force $key | Out-Null }; Set-ItemProperty -LiteralPath $key -Name $r.name -Value $(if ("$($r.value)" -eq '0') { 1 } else { 0 }) -Type DWord -ErrorAction SilentlyContinue } } }
Give; Check 'every app the level removes by itself is installed, with two promoted ones and one of the user''s own' ((Here).Count -eq $all.Count) "$((Here).Count)"
Check 'the second Windows has no history of its own' ((Records).Count -eq 0 -and -not (Test-Path $history))

function Open-And-Run([string]$exe, [string]$who, [string]$setup) {
  $slug = $who -replace '[^A-Za-z0-9]+', '-'; $before = Here; $every = Every-App; $was = States $ids; $raw = Raw-Of; $records = (Records).Count
  try {
    Start-Window $exe; Go-Backups
    (Wait-Enabled @($words.'Profiles.Open') 60).GetCurrentPattern($invoke).Invoke(); Answer-FileDialog $setup "$slug-1-file-dialog"
    $button = Wait-Enabled @($words.'Profiles.Run', $words.'Profiles.RunAgain') 120; Start-Sleep 1; Shot "$slug-2-preview"; (Texts $root) | Set-Content "C:\Host\out\$slug-preview.txt" -Encoding UTF8
    Check "[window of $who] the file is opened with the file dialog and nothing has changed yet" (-not (Compare-Object $every (Every-App)) -and -not (Differs $raw $(States $ids | Out-Null; Raw-Of)) -and (Records).Count -eq $records)
    $button.GetCurrentPattern($invoke).Invoke(); $d = Dialog; Shot "$slug-3-confirm"; (Texts $d) | Set-Content "C:\Host\out\$slug-confirm.txt" -Encoding UTF8
    (@($d.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::Button))) | Where-Object { $_.Current.Name -eq $words.'Profiles.Run' } | Select-Object -First 1).GetCurrentPattern($invoke).Invoke()
    Wait-Record $records 420; Shot "$slug-4-after"
  } catch { Say "FAIL  [window of $who] the test stopped: $($_.Exception.Message) $($_.InvocationInfo.PositionMessage -replace '\s+', ' ')"; Shot "$slug-stopped" }
  finally { Close-Window }
  $after = Here; $everyAfter = Every-App; $now = States $ids; $gone = @($before | Where-Object { $after -notcontains $_ }); $changed = @(Compare-Object @($raw) @(Raw-Of)).Count
  $every | Set-Content "C:\Host\out\every-app-$slug-before.txt" -Encoding UTF8; $everyAfter | Set-Content "C:\Host\out\every-app-$slug-after.txt" -Encoding UTF8
  "before ($($before.Count)): $($before -join ', ')`r`nafter ($($after.Count)): $($after -join ', ')`r`ngone ($($gone.Count)): $($gone -join ', ')" | Set-Content "C:\Host\out\apps-$slug.txt" -Encoding UTF8
  ($ids | ForEach-Object { "{0,-45} before {1,-20} after {2}" -f $_, $was[$_], $now[$_] }) | Set-Content "C:\Host\out\settings-$slug.txt" -Encoding UTF8
  Check "[window of $who] the run is recorded and changed Windows" ((Records).Count -eq $records + 1 -and $changed -ge 10) "$((Records).Count - $records) record(s), $changed values differ"
  [pscustomobject]@{ Ran = (Records).Count -eq $records + 1 -and $changed -ge 10; Before = $before; After = $after; Gone = $gone; Every = $every; EveryAfter = $everyAfter; Set = @($ids | Where-Object { $was[$_] -ne 'yes' -and $now[$_] -eq 'yes' }); Missing = @($listed | Where-Object { $now[$_] -eq 'no' }); Unread = @($listed | Where-Object { $now[$_] -eq "can't be read here" }); Raw = $raw }
}
function No-App-Gone($r, [string]$who) {   # says something only about a setup that was run
  if (-not $r.Ran) { Say "FAIL  [window of $who] whether apps are gone was NOT checked: the setup was not run"; return }
  Check "[window of $who] no app is gone: the whole list of packages is the same" ($r.Before.Count -eq $all.Count -and $r.Gone.Count -eq 0 -and -not (Compare-Object $r.Every $r.EveryAfter)) "stand-ins $($r.Before.Count) before, $($r.After.Count) after; every package $($r.Every.Count) before, $($r.EveryAfter.Count) after"
}
function Put-Back($r, [string]$exe, [string]$who) {   # with the command line: this run is about opening and running, and Undo has its own checks
  if (-not $r.Ran) { return }
  $null = RunCli $exe @('windows', 'revert', '--run', (Records)[-1].Directory.Name, '--apply'); $null = States $ids; $not = Differs $r.Raw (Raw-Of)
  Check "[command line of $who] Undo puts every value back" (-not $not) $not
}
$old = Open-And-Run $oldExe 'published 1.0.0' $file; No-App-Gone $old 'published 1.0.0'
Info '[window of published 1.0.0] settings' "$($old.Set.Count) put in place; listed and not in place: $($old.Missing -join ', '); can't be read here: $($old.Unread -join ', ')"
Check '[window of published 1.0.0] the settings in the file are in place' ($old.Set.Count -ge 10 -and $old.Missing.Count -eq 0) "$($old.Set.Count)"
Put-Back $old $oldCli '1.0.0'
$new = Open-And-Run $appExe 'this build' $file; No-App-Gone $new 'this build'
$preview = Get-Content -Encoding UTF8 'C:\Host\out\this-build-preview.txt' -ErrorAction SilentlyContinue; $outcome = $words.'Profiles.SavedOutcome' -replace '\{0\}', 'Maximum performance'
Check '[window of this build] the setup is shown by its level, and the removed apps are offered' (@($preview | Where-Object { $_ -match [regex]::Escape($outcome) }).Count -gt 0 -and @($preview | Where-Object { $_ -match '^19 apps were removed on the other PC' }).Count -gt 0) (@($preview | Where-Object { $_ -match [regex]::Escape($outcome) -or $_ -match 'removed on the other PC' }) -join ' | ')
Info '[window of this build] settings' "$($new.Set.Count) put in place; listed and not in place: $($new.Missing -join ', ')"
Check 'both windows put the same settings in place' (-not (Compare-Object @($old.Set + 'x') @($new.Set + 'x'))) "only this build: $(@($new.Set | Where-Object { $old.Set -notcontains $_ }) -join ', '); only 1.0.0: $(@($old.Set | Where-Object { $new.Set -notcontains $_ }) -join ', ')"
Put-Back $new $cli 'this build'

$control = 'C:\setup\control.profile.json'; $text = [IO.File]::ReadAllText($file); $swapped = $text -replace '"levels"\s*:', '"windowsPresets":'
[IO.File]::WriteAllText($control, $swapped, (New-Object Text.UTF8Encoding $false)); Copy-Item $control 'C:\Host\out'
if ($swapped -eq $text) { Say 'FAIL  [control] the file names no level, so the control can''t be made' }
else {
  $bad = Open-And-Run $oldExe 'published 1.0.0 control' $control
  Check '[control, window of published 1.0.0] with the level''s name where 794250d wrote it, the same comparison sees apps go' ($bad.Gone.Count -eq $byLevel.Count) "$($bad.Before.Count) before, $($bad.After.Count) after, gone: $(Names $bad.Gone)"
}
Say 'NOT COVERED: the real Store apps, a second physical PC, a PC whose own disk and adapter Mesura judges.'
Say "== done $(Get-Date -Format s)"
