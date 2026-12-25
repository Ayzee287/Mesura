# Inside Windows Sandbox: the question about administrator rights at start, answered with "continue", and whether Mesura is still there afterwards. The dialog is then the only window there has been.
#   packages = a folder with packages.json whose cli points at Mesura\cli\mesura.exe (Mesura.exe above it), and en.json.
# Everything in the Sandbox runs with administrator rights, so Mesura is started with runas /trustlevel, which takes them away; the check reads that back from Mesura's own start-up log.
. 'C:\Host\tools\sandbox\inside\common.ps1'
$ErrorActionPreference = 'Continue'
Say "== start-dialog $(Get-Date -Format s) (admin: $(Is-Admin))"
$from = Split-Path (Split-Path (Join-Path 'C:\Host\packages' $packages.cli)); $words = Get-Content -Raw -Encoding UTF8 'C:\Host\packages\en.json' | ConvertFrom-Json
Info "window: $((Get-Item (Join-Path $from 'Mesura.exe')).VersionInfo.ProductVersion)" (Get-FileHash (Join-Path $from 'Mesura.exe')).Hash
Set-StandardRoot
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$A = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]; $any = [System.Windows.Automation.Condition]::TrueCondition
function Shot([string]$name) { $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $i = New-Object Drawing.Bitmap $b.Width, $b.Height; $g = [Drawing.Graphics]::FromImage($i); $g.CopyFromScreen(0, 0, 0, 0, $i.Size); $i.Save("C:\Host\out\$name.png"); $g.Dispose(); $i.Dispose() }
function Button([int]$id, [string]$name) {
  foreach ($w in @($A::RootElement.FindAll($TS::Children, $any) | Where-Object { $_.Current.ProcessId -eq $id })) {
    $b = @($w.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name))) | Where-Object { $_.Current.ControlType -eq $CT::Button }) | Select-Object -First 1
    if ($b) { return $b }
  }
}
function Until([scriptblock]$is, [int]$seconds) { $end = (Get-Date).AddSeconds($seconds); while ((Get-Date) -lt $end) { $r = & $is; if ($r) { return $r }; Start-Sleep -Milliseconds 300 } }
# preferences: what is saved before the start ('' = a first start); button: the one that continues without administrator rights
function Case([string]$what, [string]$folder, [string]$preferences, [string]$button) {
  Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
  if ($preferences) { New-Item -ItemType Directory -Force (Join-Path $data 'Setup') | Out-Null; [IO.File]::WriteAllText((Join-Path $data 'Setup\app-settings.json'), $preferences) }
  if (-not (Test-Path $folder)) { Copy-Item $from $folder -Recurse }
  Start-Process runas.exe -ArgumentList '/trustlevel:0x20000', "`"$folder\Mesura.exe`"" -WindowStyle Hidden
  $p = Until { Get-Process Mesura -ErrorAction SilentlyContinue | Select-Object -First 1 } 30
  if (-not $p) { Check "[$what] Mesura started" $false; return }
  $null = $p.Handle; $b = Until { Button $p.Id $button } 60; Shot "$what-asked"
  Check "[$what] the question is there" ([bool]$b)
  if ($b) {
    $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 15; $p.Refresh(); Shot "$what-after"
    $windows = if ($p.HasExited) { 0 } else { @($A::RootElement.FindAll($TS::Children, $any) | Where-Object { $_.Current.ProcessId -eq $p.Id }).Count }
    Check "[$what] fifteen seconds after 'continue' Mesura runs and its window is open" (-not $p.HasExited -and $windows -gt 0) $(if ($p.HasExited) { "it ended, exit code $($p.ExitCode)" } else { "$windows window(s)" })
    if (-not $p.HasExited) { [void]$p.CloseMainWindow(); Check "[$what] and closing the window ends it" ($p.WaitForExit(20000)) }
  }
  if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force; Start-Sleep 1 }
  $log = Get-ChildItem $data -Recurse -Filter 'mesura-startup.log' -ErrorAction SilentlyContinue | Select-Object -First 1
  if ($log) { Copy-Item $log.FullName "C:\Host\out\$what-startup.log"; Check "[$what] it ran without administrator rights" ((Get-Content -Raw $log.FullName) -match 'elevated now: False') }
}
Case 'user-folder-first-start' (Join-Path $env:LOCALAPPDATA 'MesuraCheck') '' $words.'Common.Continue'
Case 'program-files-ask' (Join-Path $env:ProgramFiles 'MesuraCheck') '{ "Language": "en", "StartupMode": "ask" }' $words.'Start.Continue'
# Escape answers nothing: Mesura goes on to its window, no second dialog comes, and a ticked "don't show again" isn't saved.
Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
Start-Process runas.exe -ArgumentList '/trustlevel:0x20000', "`"$(Join-Path $env:LOCALAPPDATA 'MesuraCheck')\Mesura.exe`"" -WindowStyle Hidden
$p = Until { Get-Process Mesura -ErrorAction SilentlyContinue | Select-Object -First 1 } 30
$b = if ($p) { $null = $p.Handle; Until { Button $p.Id $words.'Common.Continue' } 60 }
Check '[escape] the question is there' ([bool]$b)
if ($b) {
  $box = @($A::RootElement.FindAll($TS::Children, $any) | Where-Object { $_.Current.ProcessId -eq $p.Id } | ForEach-Object { $_.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $words.'Start.RememberShared'))) } | Where-Object { $_.Current.ControlType -eq $CT::CheckBox }) | Select-Object -First 1
  if ($box) { $box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() }
  Check '[escape] the box is ticked' ($box -and $box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq 'On')
  $box.SetFocus(); Start-Sleep 1; [System.Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep 12; $p.Refresh(); Shot 'escape-after'
  $home1 = if (-not $p.HasExited) { Button $p.Id $words.'Nav.Home' }
  Check '[escape] the question is gone, Mesura runs and its main window is open' (-not $p.HasExited -and -not (Button $p.Id $words.'Common.Continue') -and $home1)
  Check '[escape] no second dialog came' (-not (Button $p.Id $words.'Common.Ok'))
  $saved = if (Test-Path (Join-Path $data 'Setup\app-settings.json')) { Get-Content -Raw (Join-Path $data 'Setup\app-settings.json') } else { '' }
  Check '[escape] no choice was saved' ($saved -notmatch '"StartupMode"\s*:\s*"')  $(if ($saved) { ([regex]::Match($saved, '"StartupMode"[^,}]*')).Value } else { 'no preferences file' })
}
if ($p -and -not $p.HasExited) { Stop-Process -Id $p.Id -Force }
Say "== done $(Get-Date -Format s)"
