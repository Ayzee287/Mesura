# Inside Windows Sandbox: mesura config import killed in the middle, for real, and what the next start makes of it. NO Discord is installed: Discord's and Vencord's settings files are written by
# hand in the shape the real ones have. The command line is held still and ended at the moment the second app's backup is there, so the first app's file is already replaced.
#   1. the killed import leaves a journal and no record;
#   2. the next start turns it into one interrupted record that calls nothing applied, once;
#   3. Undo in the window (Backups > App settings): answered with Cancel first (nothing may change and nothing may be recorded, and the check of the result must say "not undone"), then confirmed:
#      the files are back byte for byte AND the history holds one new, successful undo for each app. A window that can't be driven is a FAIL and the result of Undo is then "not checked".
# packages = a folder with packages.json whose cli points at Mesura\cli\mesura.exe, with Mesura.exe above it.
. 'C:\Host\tools\sandbox\inside\common.ps1'
Say "== import-interrupted $(Get-Date -Format s) (admin: $(Is-Admin))"
$cli = Join-Path 'C:\Host\packages' $packages.cli; $appExe = Join-Path (Split-Path (Split-Path $cli)) 'Mesura.exe'
Info "mesura $((Get-Item $cli).VersionInfo.ProductVersion)" (Get-FileHash $cli).Hash
$work = 'C:\Host\out\files'; New-Item -ItemType Directory -Force $work | Out-Null
$history = Join-Path $data 'Setup\history'; $utf8 = New-Object Text.UTF8Encoding $false
$vs = Join-Path $env:APPDATA 'Vencord\settings\settings.json'; $ds = Join-Path $env:APPDATA 'discord\settings.json'
New-Item -ItemType Directory -Force (Split-Path $vs), (Split-Path $ds) | Out-Null
[IO.File]::WriteAllText($vs, '{ "autoUpdate": true, "autoUpdateNotification": true, "useQuickCss": true, "frameless": false, "plugins": { "ChatInputButtonAPI": { "enabled": true } } }', $utf8)
[IO.File]::WriteAllText($ds, '{ "BACKGROUND_COLOR": "#121214", "IS_MAXIMIZED": false, "MIN_WIDTH": 940, "MIN_HEIGHT": 500 }', $utf8)
$before = @{ $vs = (Get-FileHash $vs).Hash; $ds = (Get-FileHash $ds).Hash }
function Changed { @($vs, $ds | Where-Object { (Get-FileHash $_).Hash -ne $before[$_] }) }
RunCli $cli @('config', 'export', '--out', "$work\bundle.json") | Out-Null
$b = Get-Content -Raw "$work\bundle.json" | ConvertFrom-Json
$b.apps.vencord.values.'vencord.autoUpdate' = 'false'; $b.apps.discord.values.'discord.backgroundColor' = '"#123456"'
[IO.File]::WriteAllText("$work\bundle.json", ($b | ConvertTo-Json -Depth 20), $utf8)
$order = @([regex]::Matches((RunCli $cli @('config', 'import', '--in', "$work\bundle.json")), '(?m)^\s+(Vencord|Discord): would write') | ForEach-Object { $_.Groups[1].Value })
Check '[1] the preview would write both apps and wrote nothing' ($order.Count -eq 2 -and @(Changed).Count -eq 0) ($order -join ', then ')
$last = @{ Vencord = 'vencord-main.json'; Discord = 'discord-main.json' }[$order[1]]

Add-Type -TypeDefinition @'
using System; using System.Diagnostics; using System.IO; using System.Runtime.InteropServices;
public static class Killer {
  [DllImport("ntdll.dll")] static extern int NtSuspendProcess(IntPtr h);
  public static bool At(Process p, string history, string file, int seconds) {
    var h = p.Handle; var t = Stopwatch.StartNew();
    while (t.Elapsed.TotalSeconds < seconds && !p.HasExited) {
      try { foreach (var d in Directory.GetDirectories(history)) if (File.Exists(Path.Combine(d, "backups", file))) { NtSuspendProcess(h); p.Kill(); p.WaitForExit(); return true; } } catch (DirectoryNotFoundException) { }
    }
    return false;
  }
}
'@
$psi = New-Object Diagnostics.ProcessStartInfo $cli, "config import --in `"$work\bundle.json`" --apply"
$psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
$killed = [Killer]::At([Diagnostics.Process]::Start($psi), $history, $last, 60)
Info '[1] new files the kill left beside the apps'' own' ((@(Get-ChildItem (Split-Path $vs), (Split-Path $ds) -Filter '*mesura-tmp' | ForEach-Object { $_.FullName }) -join ', ') + ' (none if empty)')
$changed = @(Changed | ForEach-Object { Split-Path (Split-Path $_) -Leaf })
$journals = @(Get-ChildItem $history -Recurse -Filter 'journal.jsonl'); $records = @(Get-ChildItem $history -Recurse -Filter 'run.json')
$journals | ForEach-Object { Copy-Item $_.FullName "$work\journal-at-the-kill.jsonl" }
Check '[1] the import was ended in the middle: a file is replaced, a journal is there and no record' ($killed -and $changed.Count -ge 1 -and $journals.Count -eq 1 -and $records.Count -eq 0) "killed $killed; replaced: $($changed -join ', '); $($journals.Count) journal(s), $($records.Count) record(s)"

$list = RunCli $cli @('history', 'list'); $list | Set-Content "$work\history-list.txt" -Encoding UTF8
$record = @(Get-ChildItem $history -Directory | Where-Object { $_.Name -match '-interrupted$' })
Check '[2] the next start says so and keeps it as one interrupted run' ($record.Count -eq 1 -and $list -match 'while it was writing app settings') (($list -split "`r?`n" | Select-Object -First 1))
if ($record.Count -ne 1) { Say "== done $(Get-Date -Format s)"; return }
Copy-Item (Join-Path $record[0].FullName 'run.json') "$work\run-interrupted.json"
$run = Get-Content -Raw -Encoding UTF8 (Join-Path $record[0].FullName 'run.json') | ConvertFrom-Json
Check '[2] it names exactly the apps whose file is replaced, and calls no setting applied' (@($run.config).Count -eq $changed.Count -and @($run.config | Where-Object { @($_.applied).Count -gt 0 -or $_.status -ne 'Failed' -or @($_.written).Count -ne 1 }).Count -eq 0) (@($run.config | ForEach-Object { "$($_.appName)=$($_.status)" }) -join ', ')
$show = RunCli $cli @('history', 'show', '--id', $record[0].Name); $show | Set-Content "$work\history-show.txt" -Encoding UTF8
Info '[2] history show' (($show -split "`r?`n" | Where-Object { $_ }) -join ' | ')
$later = RunCli $cli @('history', 'list')
Check '[2] a later start says nothing new and has no journal left' ($later -notmatch 'stopped before' -and @(Get-ChildItem $history -Recurse -Filter 'journal.jsonl').Count -eq 0)

# ---- 3. Undo through the window ---------------------------------------------------------------------------------------------------------------------------------------
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$A = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]
$proc = Start-Process $appExe -ArgumentList '--no-elevate' -PassThru
$dl = (Get-Date).AddSeconds(60); while ($proc.MainWindowHandle -eq 0 -and (Get-Date) -lt $dl) { Start-Sleep -Milliseconds 400; $proc.Refresh() }
Start-Sleep 8; $mainHandle = $proc.MainWindowHandle; $root = $A::FromHandle($mainHandle)
function Prop($p, $v) { New-Object System.Windows.Automation.PropertyCondition($p, $v) }
function UiAll([string]$name, $type) { @($root.FindAll($TS::Descendants, (Prop $A::NameProperty $name))) | Where-Object { $_.Current.ControlType -eq $type } }
function Shot([string]$name) { $r = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp = New-Object Drawing.Bitmap $r.Width, $r.Height; $g = [Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen(0, 0, 0, 0, $bmp.Size); $bmp.Save("$work\$name.png"); $g.Dispose(); $bmp.Dispose() }
# The first element the search gives, looked for again and again: one look can come back without an element that is there (2026-12-24, once in seven runs: "More" was missing from the first look).
function Find([string]$what, [scriptblock]$search, [int]$seconds = 30) {
  $since = Get-Date; $looks = 0
  do {
    $looks++; $e = & $search | Select-Object -First 1
    if (-not $e) {
      if ($looks -eq 1) { $proc.Refresh(); Info "[3] the first look for '$what' found nothing" "elements $(@($root.FindAll($TS::Descendants, [System.Windows.Automation.Condition]::TrueCondition)).Count); window '$($proc.MainWindowTitle)', the same handle: $($proc.MainWindowHandle -eq $mainHandle)"; Shot "not-found-$($what -replace '[^A-Za-z]+', '-')" }
      Start-Sleep -Milliseconds 300
    }
  } while (-not $e -and (Get-Date) -lt $since.AddSeconds($seconds))
  if (-not $e) { throw "'$what' was not found in $seconds s ($looks looks; the window has $(@($root.FindAll($TS::Descendants, [System.Windows.Automation.Condition]::TrueCondition)).Count) elements)" }
  if ($looks -gt 1) { Info "[3] '$what' was found only at look $looks" "$([int]((Get-Date) - $since).TotalMilliseconds) ms" }
  $e
}
function Answer([string]$button) {
  $pick = Find "the dialog's button $button" {
    $w = @($root.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::Window))) | Select-Object -First 1
    if (-not $w) { $w = @($A::RootElement.FindAll($TS::Children, (Prop $A::ProcessIdProperty $proc.Id))) | Where-Object { $_.Current.NativeWindowHandle -ne 0 -and $_.Current.NativeWindowHandle -ne $mainHandle.ToInt32() } | Select-Object -First 1 }
    if ($w) { @($w.FindAll($TS::Descendants, (Prop $A::ControlTypeProperty $CT::Button))) | Where-Object { $_.Current.Name -match "^$button" } }
  }
  $pick.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 4
}
# What Undo really did, read from the disk and never from the window: the files against the ones before the import, and the records of an undo in Mesura's history.
$changedIds = @($run.config | ForEach-Object { $_.portId })
function UndoResult {
  $undone = @(Get-ChildItem $history -Directory | ForEach-Object { Join-Path $_.FullName 'run.json' } | Where-Object { Test-Path $_ } | ForEach-Object { Get-Content -Raw -Encoding UTF8 $_ | ConvertFrom-Json } | Where-Object { $_.operation -eq 'config-restore' })
  $good = @($undone | Where-Object { @($_.config).Count -eq 1 -and $_.config[0].status -eq 'Applied' -and @($_.config[0].written).Count -ge 1 } | ForEach-Object { $_.config[0].portId })
  $different = @(Changed).Count
  [pscustomobject]@{ Records = $undone.Count; Different = $different
    Undone = $changedIds.Count -ge 1 -and $different -eq 0 -and $undone.Count -eq $changedIds.Count -and (@($good | Sort-Object) -join ',') -eq (@($changedIds | Sort-Object) -join ',')
    Text = "files that differ from before the import: $different; undo records: $($undone.Count), successful for: $(if ($good) { $good -join ', ' } else { '-' })" }
}
$undoChecked = $false
try {
  Shot 'window-at-first'
  (Find 'More' { @($root.FindAll($TS::Descendants, (Prop $A::NameProperty 'More'))) | Where-Object { $_.GetCurrentPropertyValue($A::IsTogglePatternAvailableProperty) } }).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -Milliseconds 800
  (Find 'Backups' { @($A::RootElement.FindAll($TS::Descendants, (Prop $A::NameProperty 'Backups'))) | Where-Object { $_.Current.ControlType -eq $CT::RadioButton } }).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep 2
  (Find 'App settings' { UiAll 'App settings' $CT::RadioButton }).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep 3
  $null = Find 'Undo last change' { UiAll 'Undo last change' $CT::Button }
  Shot 'backups-before-undo'
  $undo = @(UiAll 'Undo last change' $CT::Button)
  Check '[3] the window offers Undo for each app the interrupted run replaced' ($undo.Count -eq $changed.Count) "$($undo.Count) button(s)"
  $was = UndoResult
  Check '[3] right before Undo the replaced files still differ and no undo is recorded, so what follows can only come from Undo' ($changed.Count -ge 1 -and $was.Different -eq $changed.Count -and $was.Records -eq 0) $was.Text
  $undo[0].GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Answer 'Cancel'
  $not = UndoResult
  Check '[3] control: Undo answered with Cancel changes nothing, records nothing, and is judged NOT undone' (-not $not.Undone -and $not.Different -eq $changed.Count -and $not.Records -eq 0) $not.Text
  Shot 'backups-after-cancel'
  # The button of an app goes away when its settings are back, so the first one left is always the next to press.
  for ($n = 0; $n -lt $changed.Count; $n++) { (Find 'Undo last change' { UiAll 'Undo last change' $CT::Button }).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Answer 'Undo' }
  $is = UndoResult; $undoChecked = $true
  Shot 'backups-after-undo'
  Check '[3] after Undo the files are byte for byte as before the import and the history holds one successful undo for each app' $is.Undone $is.Text
  Get-ChildItem $history -Directory | Where-Object { $_.Name -match 'config-restore' } | ForEach-Object { Copy-Item (Join-Path $_.FullName 'run.json') "$work\run-$($_.Name).json" }
} catch { Say "FAIL  [3] the window test stopped: $($_.Exception.Message) $($_.InvocationInfo.PositionMessage -replace '\s+', ' ')"; Shot 'window-stopped' }
finally { if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force } }
if (-not $undoChecked) { Say "FAIL  [3] the result of Undo was NOT checked: the window test ended before it. $((UndoResult).Text)" }
$litter = @(Get-ChildItem (Split-Path $vs), (Split-Path $ds) -Filter '*mesura*' | ForEach-Object { $_.FullName }) + @(Get-ChildItem $history -Recurse -Filter 'journal.jsonl' | ForEach-Object { $_.FullName })
Check '[3] no temporary file and no journal is left (says nothing about Undo by itself)' ($litter.Count -eq 0) ($litter -join ', ')
$end = RunCli $cli @('history', 'list'); $end | Set-Content "$work\history-end.txt" -Encoding UTF8
Info '[3] the history at the end' (($end -split "`r?`n" | Where-Object { $_ }) -join ' | ')
Say "== done $(Get-Date -Format s)"
