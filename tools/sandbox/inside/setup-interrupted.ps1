# Inside Windows Sandbox: a PC setup that is killed twice, stopped with Cancel, continued and undone, on a real registry, with real services, power plans and tasks, and driven through the window.
#   [kill]    Maximum performance is started; Mesura is killed in the middle of the Windows step; started again, Continue, killed again; Continue to the end; every Undo in Activity, newest first.
#   [cancel]  the same level, stopped with Cancel once a setting that waits for a restart is written; Continue to the end; every Undo, oldest first. The window is in Russian.
#   [ids]     two command lines import settings of two apps at the same moment, until three pairs of them have begun in one second; both records are there and each is undone on its own.
# "As before" is always read with Windows' own tools and compared value by value (Raw-Of of level-files.ps1) or byte by byte, never taken from what Mesura says; what Mesura says is then held against it:
# a title that claims all values are back while one is not is a FAIL.
# No app and no driver is installed; the Sandbox has no GPU, so "hardware-accelerated GPU scheduling", the fourth setting that waits for a restart, is not covered, and neither is a restart itself.
# packages = a folder with packages.json whose cli points at Mesura\cli\mesura.exe (Mesura.exe above it), windows.catalog.json, en.json and ru.json.
. 'C:\Host\tools\sandbox\inside\common.ps1'
$ErrorActionPreference = 'Continue'
Say "== setup-interrupted $(Get-Date -Format s) on $([Environment]::OSVersion.Version) (admin: $(Is-Admin))"
$cli = Join-Path 'C:\Host\packages' $packages.cli; $appExe = Join-Path (Split-Path (Split-Path $cli)) 'Mesura.exe'
Info "window: $((Get-Item $appExe).VersionInfo.ProductVersion)" (Get-FileHash $appExe).Hash
$history = Join-Path $data 'Setup\history'; $pending = Join-Path $data 'Setup\pending-setup.json'; $utf8 = New-Object Text.UTF8Encoding $false
$json = [IO.File]::ReadAllText('C:\Host\packages\windows.catalog.json'); $json = [regex]::Replace($json, '(?m)^\s*//.*$', ''); $json = [regex]::Replace($json, ',(\s*[}\]])', '$1')
$catalog = @{}; $levels = $json | ConvertFrom-Json; foreach ($o in $levels.operations) { $catalog[$o.id] = $o }
$ids = @(($levels.presets | Where-Object { $_.id -eq 'maximum-performance' }).operations | Where-Object { $catalog[$_] -and -not $catalog[$_].appx } | Sort-Object -Unique)
$waiting = @($ids | Where-Object { $catalog[$_].effect }); $first = 'system.ntfs-last-access-off'   # the first of them the plan writes; the others come right before its end, so waiting for them all leaves nothing to stop

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$A = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]; $script:scheme = ''
$invoke = [System.Windows.Automation.InvokePattern]::Pattern; $select = [System.Windows.Automation.SelectionItemPattern]::Pattern; $toggle = [System.Windows.Automation.TogglePattern]::Pattern
foreach ($from in @{ 'level-files.ps1' = @('Registry-Set', 'Power-Set', 'State-Of', 'States', 'Raw-Of', 'Differs', 'Records', 'Prop', 'Shot', 'Find', 'Wait-Enabled', 'Texts', 'Dialog', 'Close-Window'); 'level-ui.ps1' = @('Wait-Find', 'Start-Window') }.GetEnumerator()) {
  $helpers = [System.Management.Automation.Language.Parser]::ParseFile("C:\Host\tools\sandbox\inside\$($from.Key)", [ref]$null, [ref]$null)
  foreach ($name in $from.Value) {
    $f = $helpers.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name }, $true)
    if (-not $f) { throw "$($from.Key) has no function $name" }
    . ([scriptblock]::Create($f.Extent.Text))
  }
}
Add-Type -TypeDefinition @'
using System; using System.Diagnostics; using System.IO; using System.Runtime.InteropServices;
public static class Journal {
  [DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr h);
  static string Text(string history) {
    try { foreach (var d in Directory.GetDirectories(history)) { var f = Path.Combine(d, "journal.jsonl"); if (File.Exists(f)) using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var r = new StreamReader(s)) return r.ReadToEnd(); } }
    catch (IOException) { } catch (UnauthorizedAccessException) { }
    return "";
  }
  static bool Reached(string t, int lines, string[] all) { if (t.Split('\n').Length - 2 < lines) return false; foreach (var a in all) if (t.IndexOf("\"" + a + "\"") < 0) return false; return true; }
  // waits until the journal has this many changes and names all of these settings; with kill the process is held still at that moment and ended
  public static bool At(int pid, string history, int lines, string[] all, int seconds, bool kill) {
    var p = Process.GetProcessById(pid); var h = p.Handle; var t = Stopwatch.StartNew();
    while (t.Elapsed.TotalSeconds < seconds && !p.HasExited) if (Reached(Text(history), lines, all)) { if (kill) { NtSuspendProcess(h); p.Kill(); p.WaitForExit(); } return true; }
    return false;
  }
}
'@
function Language([string]$l) { $script:words = Get-Content -Raw -Encoding UTF8 "C:\Host\packages\$l.json" | ConvertFrom-Json; $script:level = if ($l -eq 'ru') { "$([char]0x041C)*" } else { 'Maximum performance' }
  Get-ChildItem (Join-Path $data 'Setup') -Filter 'app-settings*' -ErrorAction SilentlyContinue | Remove-Item; New-Item -ItemType Directory -Force (Join-Path $data 'Setup') | Out-Null
  [IO.File]::WriteAllText((Join-Path $data 'Setup\app-settings.json'), "{ `"Language`": `"$l`", `"StartupMode`": `"normal`", `"RestorePointBeforeChanges`": false, `"CheckForUpdates`": false }", $utf8) }
function Page([string]$key) {   # in the dock, or in the menu behind More
  for ($n = 0; $n -lt 8; $n++) {
    $r = @($A::RootElement.FindAll($TS::Descendants, (Prop $A::NameProperty $words.$key))) | Where-Object { $_.Current.ControlType -eq $CT::RadioButton } | Select-Object -First 1
    if ($r) { $r.GetCurrentPattern($select).Select(); Start-Sleep 2; return }
    $more = @($root.FindAll($TS::Descendants, (Prop $A::NameProperty $words.'Nav.More'))) | Where-Object { $_.GetCurrentPropertyValue($A::IsTogglePatternAvailableProperty) } | Select-Object -First 1
    if ($more) { $more.GetCurrentPattern($toggle).Toggle() }; Start-Sleep 1
  }
  throw "the page $key was not found"
}
function In-Dialog([string]$button) {   # the dialog is there a moment before its buttons are, so they are waited for
  $dl = (Get-Date).AddSeconds(20)
  do { $d = Dialog; $b = if ($d) { @($d.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::Button))) | Where-Object { $_.Current.Name -eq $button -and $_.Current.IsEnabled } | Select-Object -First 1 }; if (-not $b) { Start-Sleep -Milliseconds 300 } } while (-not $b -and (Get-Date) -lt $dl)
  if (-not $b) { throw "the dialog has no button '$button'" }
  $b.GetCurrentPattern($invoke).Invoke()
}
function Not-Set {   # every plain value of the level gets another one, so there is something to change and to bring back
  foreach ($i in $ids) { foreach ($r in @($catalog[$i].registry | Where-Object { $_ -and -not $_.setBits -and -not $_.clearBits -and $_.type -eq 'dword' })) {
    $key = "$(if ($r.hive -eq 'HKCU') { 'HKCU:' } else { 'HKLM:' })\$($r.path)"
    if (Registry-Set $r) { if (-not (Test-Path -LiteralPath $key)) { New-Item -Force $key | Out-Null }; Set-ItemProperty -LiteralPath $key -Name $r.name -Value $(if ("$($r.value)" -eq '0') { 1 } else { 0 }) -Type DWord -ErrorAction SilentlyContinue } } }
}
function Now { $null = States $ids; Raw-Of }
function Start-Level {
  Page 'Nav.Optimize'
  $dl = (Get-Date).AddSeconds(90); do { $card = @($root.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::RadioButton))) | Where-Object { $_.Current.Name -like $level -and $_.Current.Name -ne $words.'Nav.Optimize' -and $_.Current.Name -match 'performance|\u043F\u0440\u043E\u0438\u0437\u0432\u043E\u0434' } | Select-Object -First 1; Start-Sleep -Milliseconds 400 } while (-not $card -and (Get-Date) -lt $dl)
  if (-not $card) { throw 'the card of the level was not found' }
  $card.GetCurrentPattern($select).Select(); Start-Sleep 3
  $script:apply = Wait-Enabled @($words.'Setup.Review') 120
  foreach ($section in 'Setup.Section.Runtimes', 'Setup.Section.Apps') { $s = Find $words.$section $CT::CheckBox; if ($s -and "$($s.GetCurrentPattern($toggle).Current.ToggleState)" -eq 'On') { $s.GetCurrentPattern($toggle).Toggle() } }
  Start-Sleep 1; $apply.GetCurrentPattern($invoke).Invoke(); In-Dialog $words.'Setup.Apply'
}
function Continue-Setup { Page 'Nav.Optimize'; (Wait-Enabled @($words.'Setup.Continue') 90).GetCurrentPattern($invoke).Invoke() }
function Wait-Finished { $dl = (Get-Date).AddSeconds(420); while ((Test-Path $pending) -and (Get-Date) -lt $dl) { Start-Sleep 1 }; Start-Sleep 4; if (Test-Path $pending) { throw 'the setup did not finish' } }
function Entries { @(Records | ForEach-Object { $_.Directory.Name }) }
function Keep-Records([string]$tag) { foreach ($r in Records) { $d = "C:\Host\out\records-$tag"; New-Item -ItemType Directory -Force $d | Out-Null; Copy-Item $r.FullName "$d\$($r.Directory.Name).json" } }
# The Undo buttons of the entries that aren't an undo themselves (those can be undone too, and would set the values again). An entry reads: title, "when · can be undone", state, Undo.
function Undo-Buttons {
  $putBack = @('Activity.WindowsReverted.one', 'Activity.WindowsReverted.few', 'Activity.WindowsReverted.many', 'Activity.WindowsReverted.other', 'Activity.MixedReverted', 'Activity.ConfigRestored' | ForEach-Object { "$($words.$_)".Split([char[]]'{1')[0].Trim() } | Where-Object { $_ })
  $all = @($root.FindAll($TS::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) | Where-Object { $_.Current.ControlType -eq $CT::Text -or $_.Current.ControlType -eq $CT::Button }
  for ($i = 0; $i -lt $all.Count; $i++) {
    if ($all[$i].Current.ControlType -ne $CT::Button -or $all[$i].Current.Name -ne $words.'Undo.Action' -or -not $all[$i].Current.IsEnabled) { continue }
    $title = ''; for ($j = $i - 1; $j -gt 0 -and $j -ge $i - 8; $j--) { if ($all[$j].Current.Name -match '\d\d:\d\d .+') { $title = $all[$j - 1].Current.Name; break } }
    if (-not ($putBack | Where-Object { $title.StartsWith($_) })) { $all[$i] }
  }
}
# Every Undo that Activity offers, one after another; what the window says after each is held against the values Windows really has.
function Undo-All([string]$tag, $before, [switch]$OldestFirst) {
  Page 'Nav.Activity'; $all = $words.'Undo.Done'; $false_ = @(); $n = 0
  while ($n -lt 12) {
    $dl = (Get-Date).AddSeconds(20); do { $buttons = @(Undo-Buttons); Start-Sleep -Milliseconds 500 } while (-not $buttons -and (Get-Date) -lt $dl)
    if (-not $buttons) { break }
    $n++; $had = (Records).Count
    $(if ($OldestFirst) { $buttons[-1] } else { $buttons[0] }).GetCurrentPattern($invoke).Invoke(); In-Dialog $words.'Undo.Action'
    $dl = (Get-Date).AddSeconds(180); while ((Records).Count -le $had -and (Get-Date) -lt $dl) { Start-Sleep 1 }; Start-Sleep 4
    Shot "$tag-undo-$n"; $texts = @(Texts $root); $texts | Set-Content "C:\Host\out\$tag-undo-$n.txt" -Encoding UTF8
    $title = @('Undo.Done', 'Undo.DoneAfterRestart', 'Undo.DoneThisEntry', 'Undo.Partial', 'Undo.NothingLeft', 'Undo.NothingPutBack' | Where-Object { $t = $words.$_; $t -and @($texts | Where-Object { $_.StartsWith($t) }).Count }); $left = Differs $before (Now)
    Info "[$tag] undo $n" "window: $($title -join ', '); still different: $(if ($left) { @($left -split '; ').Count } else { 0 }) line(s)"
    if ($title -contains 'Undo.Done' -and $left) { $false_ += "undo $n" }; $last = $title
    if ((Records).Count -le $had) { break }
  }
  Check "[$tag] the window never said all previous values are back while one was not" ($n -gt 0 -and $false_.Count -eq 0) "$n undo(s); false: $($false_ -join ', ')"
  Check "[$tag] and after the last one it says that they are" ($last -contains 'Undo.Done' -or $last -contains 'Undo.DoneAfterRestart') ($last -join ', ')
  $n
}
function Judge([string]$tag, $before, [int]$undos) {
  $left = Differs $before (Now); $left | Set-Content "C:\Host\out\$tag-not-back.txt" -Encoding UTF8
  Check "[$tag] after every Undo each value of the level is what it was before the setup" ($undos -gt 0 -and -not $left) $(if ($left) { $left.Substring(0, [Math]::Min(700, $left.Length)) } else { "$(@($before).Count) values compared, $undos undo(s)" })
  Check "[$tag] no journal is left" (@(Get-ChildItem $history -Recurse -Filter 'journal.jsonl').Count -eq 0)
}

# ---- killed twice --------------------------------------------------------------------------------------------------------------------------------------------------------------
try {
  Language 'en'; Not-Set; $before = Now; $before | Set-Content 'C:\Host\out\kill-before.txt' -Encoding UTF8
  Start-Window $appExe; Start-Level
  $one = [Journal]::At($proc.Id, $history, 12, @(), 240, $true); $afterOne = Now
  Check '[kill] Mesura was ended in the middle of the setup, with settings changed' ($one -and (Differs $before $afterOne)) "$(@((Differs $before $afterOne) -split '; ').Count) lines differ"
  Start-Window $appExe; Info '[kill] entries after the first restart' ((Entries) -join ', '); Page 'Nav.Optimize'; Shot 'kill-continue'; Continue-Setup
  $two = [Journal]::At($proc.Id, $history, 8, @(), 240, $true); $afterTwo = Now
  Check '[kill] and a second time, after more settings were changed' ($two -and (Differs $afterOne $afterTwo)) "$(@((Differs $afterOne $afterTwo) -split '; ').Count) lines differ from the first kill"
  Start-Window $appExe; $entries = Entries
  Check '[kill] the two interruptions have a record each' (@($entries | Where-Object { $_ -match '-interrupted(-\d+)?$' }).Count -eq 2) ($entries -join ', ')
  Continue-Setup; Wait-Finished; Shot 'kill-finished'; Keep-Records 'kill'
  Info '[kill] when the setup is finished' "$(@((Differs $before (Now)) -split '; ').Count) lines differ from before; entries: $((Entries) -join ', ')"
  Judge 'kill' $before (Undo-All 'kill' $before)
} catch { Say "FAIL  [kill] the test stopped: $($_.Exception.Message) $($_.InvocationInfo.PositionMessage -replace '\s+', ' ')"; Shot 'kill-stopped' } finally { Close-Window }

# ---- stopped with Cancel -------------------------------------------------------------------------------------------------------------------------------------------------------
try {
  if (Test-Path $data) { Copy-Item $data 'C:\Host\out\data-kill' -Recurse -Force; Remove-Item $data -Recurse -Force }
  Language 'ru'; Not-Set; $before = Now; $before | Set-Content 'C:\Host\out\cancel-before.txt' -Encoding UTF8
  Start-Window $appExe; Start-Level
  $cancel = $null; $dl = (Get-Date).AddSeconds(60); $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker   # Cancel stands right before the page's button: one step in the tree, where a search of the whole window would take longer than the level does
  while (-not $cancel -and (Get-Date) -lt $dl) { try { $c = $walker.GetPreviousSibling($script:apply); if ($c -and $c.Current.ControlType -eq $CT::Button -and $c.Current.Name -eq $words.'Common.Cancel') { $cancel = $c } } catch { } }
  if (-not $cancel) { throw 'the Cancel button was not found while the setup ran' }
  $press = $cancel.GetCurrentPattern($invoke); $reached = [Journal]::At($proc.Id, $history, 1, [string[]]@($first), 120, $false); if (-not $reached) { throw 'the setup never wrote the first waiting setting' }; $press.Invoke()
  $null = Wait-Enabled @($words.'Setup.Continue') 240; Start-Sleep 2; Shot 'cancel-stopped'; $stopped = Now
  $kept = @(Records | ForEach-Object { Get-Content -Raw -Encoding UTF8 $_.FullName | ConvertFrom-Json } | ForEach-Object { $_.windows } | Where-Object { $waiting -contains $_.operationId -and @($_.changes).Count -gt 0 } | ForEach-Object { $_.operationId } | Sort-Object -Unique)
  Check '[cancel] the setup was stopped with something left to do, after a setting that waits for a restart was written' ($reached -and (Test-Path $pending) -and $kept.Count -ge 1) "waiting settings: $($waiting -join ', '); written and recorded: $($kept -join ', ')"
  Continue-Setup; Wait-Finished; Shot 'cancel-finished'; Keep-Records 'cancel'; $finished = Now
  Check '[cancel] Continue changed the rest' ([bool](Differs $stopped $finished)) "$(@((Differs $stopped $finished) -split '; ').Count) lines differ"
  $still = @(Records | ForEach-Object { Get-Content -Raw -Encoding UTF8 $_.FullName | ConvertFrom-Json } | ForEach-Object { $_.windows } | Where-Object { $kept -contains $_.operationId -and @($_.changes).Count -gt 0 } | ForEach-Object { $_.operationId } | Sort-Object -Unique)
  Check '[cancel] the record still holds the earlier values of the waiting settings' ($kept.Count -ge 1 -and -not (Compare-Object $kept $still)) ($still -join ', ')
  Judge 'cancel' $before (Undo-All 'cancel' $before -OldestFirst)
} catch { Say "FAIL  [cancel] the test stopped: $($_.Exception.Message) $($_.InvocationInfo.PositionMessage -replace '\s+', ' ')"; Shot 'cancel-stopped-test' } finally { Close-Window }

# ---- two at the same moment ----------------------------------------------------------------------------------------------------------------------------------------------------
try {
  if (Test-Path $data) { Copy-Item $data 'C:\Host\out\data-cancel' -Recurse -Force; Remove-Item $data -Recurse -Force }
  $work = 'C:\ids'; New-Item -ItemType Directory -Force $work | Out-Null
  $files = @{ vencord = (Join-Path $env:APPDATA 'Vencord\settings\settings.json'); discord = (Join-Path $env:APPDATA 'discord\settings.json') }
  $text = @{ vencord = '{ "autoUpdate": true, "autoUpdateNotification": true, "useQuickCss": true, "frameless": false, "plugins": { "ChatInputButtonAPI": { "enabled": true } } }'; discord = '{ "BACKGROUND_COLOR": "#121214", "IS_MAXIMIZED": false, "MIN_WIDTH": 940, "MIN_HEIGHT": 500 }' }
  foreach ($k in 'vencord', 'discord') { New-Item -ItemType Directory -Force (Split-Path $files[$k]) | Out-Null; [IO.File]::WriteAllText($files[$k], $text[$k], $utf8) }
  $null = RunCli $cli @('config', 'export', '--out', "$work\all.json")
  foreach ($k in 'vencord', 'discord') {
    $b = Get-Content -Raw "$work\all.json" | ConvertFrom-Json
    if ($k -eq 'vencord') { $b.apps.vencord.values.'vencord.autoUpdate' = 'false'; $b.apps.PSObject.Properties.Remove('discord') } else { $b.apps.discord.values.'discord.backgroundColor' = '"#123456"'; $b.apps.PSObject.Properties.Remove('vencord') }
    [IO.File]::WriteAllText("$work\$k.json", ($b | ConvertTo-Json -Depth 20), $utf8)
  }
  $same = 0; $rounds = 0; $lost = @()
  while ($rounds -lt 12 -and $same -lt 3) {
    $rounds++; if (Test-Path $history) { Remove-Item $history -Recurse -Force }
    foreach ($k in 'vencord', 'discord') { [IO.File]::WriteAllText($files[$k], $text[$k], $utf8) }
    $hash = @{}; foreach ($k in 'vencord', 'discord') { $hash[$k] = (Get-FileHash $files[$k]).Hash }
    $two = foreach ($k in 'vencord', 'discord') { $i = New-Object Diagnostics.ProcessStartInfo $cli, "config import --in `"$work\$k.json`" --apply"; $i.UseShellExecute = $false; $i.CreateNoWindow = $true; [Diagnostics.Process]::Start($i) }
    $two | ForEach-Object { $_.WaitForExit() }
    $runs = @(Records | ForEach-Object { Get-Content -Raw -Encoding UTF8 $_.FullName | ConvertFrom-Json }); $named = @($runs | ForEach-Object { $_.config } | ForEach-Object { $_.portId } | Sort-Object -Unique)
    $seconds = @($runs | ForEach-Object { $_.startedUtc.ToString().Substring(0, 19) } | Sort-Object -Unique); $changed = @('vencord', 'discord' | Where-Object { (Get-FileHash $files[$_]).Hash -ne $hash[$_] })
    if ($runs.Count -eq 2 -and $seconds.Count -eq 1) { $same++ }
    if ($runs.Count -ne 2 -or $named.Count -ne 2 -or $changed.Count -ne 2) { $lost += "round ${rounds}: $($runs.Count) record(s) for $($changed.Count) changed file(s)"; if ($lost.Count -ge 2) { break } }
  }
  Check '[ids] two imports at the same moment have a record each, in every round, and at least three rounds had both in one second' ($lost.Count -eq 0 -and $same -ge 3) "$rounds round(s), $same with both in one second; $($lost -join '; ')"
  Info '[ids] the last round' ((Entries) -join ', '); Keep-Records 'ids'
  Language 'en'; Start-Window $appExe; Page 'Nav.Activity'
  $offered = @($root.FindAll($TS::Descendants, (Prop $A::NameProperty $words.'Undo.Action')) | Where-Object { $_.Current.ControlType -eq $CT::Button })
  $offered[0].GetCurrentPattern($invoke).Invoke(); In-Dialog $words.'Undo.Action'; Start-Sleep 5; Shot 'ids-undo-1'
  $back = @('vencord', 'discord' | Where-Object { (Get-FileHash $files[$_]).Hash -eq $hash[$_] })
  Check '[ids] Undo of one record brings its own file back byte for byte and leaves the other as it is' ($offered.Count -eq 2 -and $back.Count -eq 1) "offered $($offered.Count); back: $($back -join ', ')"
  $left = @(Undo-Buttons); if ($left.Count -ne 1) { throw "$($left.Count) entries can still be undone, not 1" }; $left[0].GetCurrentPattern($invoke).Invoke(); In-Dialog $words.'Undo.Action'; Start-Sleep 5; Shot 'ids-undo-2'
  $back = @('vencord', 'discord' | Where-Object { (Get-FileHash $files[$_]).Hash -eq $hash[$_] }); Check '[ids] and Undo of the other brings the other back' ($back.Count -eq 2) ($back -join ', ')
} catch { Say "FAIL  [ids] the test stopped: $($_.Exception.Message) $($_.InvocationInfo.PositionMessage -replace '\s+', ' ')"; Shot 'ids-stopped' } finally { Close-Window }
Say 'NOT COVERED: a restart of Windows between two parts of a setup, a real power cut, a GPU (hardware-accelerated GPU scheduling), a second physical PC.'
Say "== done $(Get-Date -Format s)"
