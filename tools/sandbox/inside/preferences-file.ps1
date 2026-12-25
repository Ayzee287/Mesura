# Inside Windows Sandbox: Mesura's own preferences file, damaged, held by another program, gone, and mended, with the window opened, a switch on Settings pressed and the window closed the ordinary way.
# Every "left as it is" is a comparison of bytes on the disk. The notice is looked at in both languages and two window sizes (screenshots), and found the way assistive technology finds it.
#   packages = a folder with packages.json whose cli points at Mesura\cli\mesura.exe (Mesura.exe above it), en.json and ru.json. A build without the notice (Candidate E) can be given too: it then shows
#   what that build does to the same files.
. 'C:\Host\tools\sandbox\inside\common.ps1'
$ErrorActionPreference = 'Continue'
Say "== preferences-file $(Get-Date -Format s) (admin: $(Is-Admin))"
$cli = Join-Path 'C:\Host\packages' $packages.cli; $appExe = Join-Path (Split-Path (Split-Path $cli)) 'Mesura.exe'
Info "window: $((Get-Item $appExe).VersionInfo.ProductVersion)" (Get-FileHash $appExe).Hash
$setup = Join-Path $data 'Setup'; $file = Join-Path $setup 'app-settings.json'; $copy = Join-Path $setup 'app-settings.last-good.json'; $utf8 = New-Object Text.UTF8Encoding $false
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class Win { [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hh, bool r); }'
$A = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]
$invoke = [System.Windows.Automation.InvokePattern]::Pattern; $select = [System.Windows.Automation.SelectionItemPattern]::Pattern; $toggle = [System.Windows.Automation.TogglePattern]::Pattern
$helpers = [System.Management.Automation.Language.Parser]::ParseFile('C:\Host\tools\sandbox\inside\level-files.ps1', [ref]$null, [ref]$null)
foreach ($name in 'Prop', 'Shot', 'Find', 'Texts') { $f = $helpers.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name }, $true); . ([scriptblock]::Create($f.Extent.Text)) }
function Mine([string]$language, [string]$updates = 'false') { "{ `"Language`": `"$language`", `"StartupMode`": `"normal`", `"ElevateAtStart`": false, `"RestorePointBeforeChanges`": false, `"UpdateChannel`": `"preview`", `"CheckForUpdates`": $updates, `"Outcome`": `"maximum-performance`", `"ProfileGroupsOff`": [ `"telemetry`" ], `"FromANewerMesura`": { `"kept`": 1 } }" }
function Clean { New-Item -ItemType Directory -Force $setup | Out-Null; Get-ChildItem $setup -Filter 'app-settings*' | Remove-Item -Force }
function Put([string]$path, [string]$text) { [IO.File]::WriteAllText($path, $text, $utf8) }
function Hash([string]$path) { if (Test-Path $path) { (Get-FileHash $path).Hash } else { 'none' } }
function Open([string]$language, [int]$w = 1280, [int]$h = 860) {
  $script:words = Get-Content -Raw -Encoding UTF8 "C:\Host\packages\$language.json" | ConvertFrom-Json
  $script:proc = Start-Process $appExe -ArgumentList '--no-elevate' -PassThru; $dl = (Get-Date).AddSeconds(60)
  while ($proc.MainWindowHandle -eq 0 -and (Get-Date) -lt $dl) { Start-Sleep -Milliseconds 300; $proc.Refresh() }
  [void][Win]::MoveWindow($proc.MainWindowHandle, 0, 0, $w, $h, $true); Start-Sleep 4; $script:root = $A::FromHandle($proc.MainWindowHandle)
}
function By([string]$id) { @($root.FindAll($TS::Descendants, (Prop $A::AutomationIdProperty $id))) | Where-Object { -not $_.Current.IsOffscreen } | Select-Object -First 1 }
function Said { $e = By 'PreferencesNotice'; if ($e) { $e.Current.Name } else { '' } }
function Press([string]$id) { $b = By $id; if (-not $b) { throw "the button $id is not there" }; $b.GetCurrentPattern($invoke).Invoke(); Start-Sleep 2 }
function Settings-Page {
  for ($n = 0; $n -lt 8; $n++) {
    $r = @($A::RootElement.FindAll($TS::Descendants, (Prop $A::NameProperty $words.'Nav.Settings'))) | Where-Object { $_.Current.ControlType -eq $CT::RadioButton } | Select-Object -First 1
    if ($r) { $r.GetCurrentPattern($select).Select(); Start-Sleep 2; return }
    $more = @($root.FindAll($TS::Descendants, (Prop $A::NameProperty $words.'Nav.More'))) | Where-Object { $_.GetCurrentPropertyValue($A::IsTogglePatternAvailableProperty) } | Select-Object -First 1
    if ($more) { $more.GetCurrentPattern($toggle).Toggle() }; Start-Sleep 1
  }
  throw 'Settings was not found'
}
function Change-A-Preference { Settings-Page; $s = Find $words.'Settings.RestorePoint' $CT::CheckBox; if (-not $s) { throw 'the restore point switch was not found' }; $s.GetCurrentPattern($toggle).Toggle(); Start-Sleep 1 }
function Close-Ordinarily { if (-not $proc.HasExited) { [void]$proc.CloseMainWindow(); if (-not $proc.WaitForExit(15000)) { Stop-Process -Id $proc.Id -Force; Info 'the window did not close by itself' }; Start-Sleep 1 } }
function Has([string]$said, [string[]]$keys) { @($keys | Where-Object { $said -notlike "*$([Management.Automation.WildcardPattern]::Escape($words.$_))*" }).Count -eq 0 }
function Case([string]$what, [scriptblock]$body) { try { & $body } catch { Say "FAIL  [$what] the test stopped: $($_.Exception.Message) $($_.InvocationInfo.PositionMessage -replace '\s+', ' ')"; Shot "$($what -replace '\W+', '-')-stopped" } finally { if ($script:held) { $script:held.Dispose(); $script:held = $null }; Close-Ordinarily } }

Case 'first start' {
  Clean; Open 'en'; Check '[first start] no notice' ((Said) -eq ''); Change-A-Preference; Close-Ordinarily
  Check '[first start] a preference changed is saved' ((Test-Path $file) -and ((Get-Content -Raw $file | ConvertFrom-Json).RestorePointBeforeChanges -eq $false)) (Hash $file)
}
Case 'good file' {
  Clean; Put $file (Mine 'en'); $was = Hash $file; Open 'en'; Settings-Page; Check '[good file] no notice' ((Said) -eq ''); Close-Ordinarily
  Check '[good file] opened and closed, it is the same byte for byte' ((Hash $file) -eq $was)
}
foreach ($l in 'en', 'ru') {
  Case "unreadable, $l" {
    Clean; Put $file "{ `"Language`": `"$l`", `"Upd"; if ($l -eq 'ru') { Put $copy (Mine 'ru') }; $was = Hash $file
    Open $l; $said = Said; Shot "unreadable-$l-1280"; $said | Set-Content "C:\Host\out\unreadable-$l.txt" -Encoding UTF8
    Check "[unreadable, $l] the notice says it is damaged, untouched and that nothing is saved" ((Has $said 'Pref.DamagedTitle', 'Pref.Damaged', 'Pref.NothingSaved', $(if ($l -eq 'ru') { 'Pref.InUseCopy' } else { 'Pref.InUseDefaults' }))) $said
    [void][Win]::MoveWindow($proc.MainWindowHandle, 0, 0, 1020, 660, $true); Start-Sleep 2; Shot "unreadable-$l-1020"
    Change-A-Preference; Shot "unreadable-$l-settings"; Close-Ordinarily
    Check "[unreadable, $l] opened, a preference changed, closed: the file is the same byte for byte" ((Hash $file) -eq $was)
    Open $l; Press 'PreferencesRepair'; Shot "repaired-$l"; $said = Said
    $kept = @(Get-ChildItem $setup -Filter 'app-settings.unreadable-*'); $new = Get-Content -Raw -Encoding UTF8 $file | ConvertFrom-Json
    Check "[unreadable, $l] Repair keeps the damaged file byte for byte, saves a whole one, and says where the old one is" ($kept.Count -eq 1 -and (Hash $kept[0].FullName) -eq $was -and $new -and $said -like "*$($kept[0].Name)*") $said
    if ($l -eq 'ru') { Check '[unreadable, ru] and the values of the last good copy are back' ($new.Outcome -eq 'maximum-performance' -and $new.UpdateChannel -eq 'preview' -and $new.FromANewerMesura.kept -eq 1) }
    Close-Ordinarily; Open $l; Check "[unreadable, $l] the next start says nothing any more" ((Said) -eq '')
  }
  Case "one bad value, $l" {
    Clean; Put $file (Mine $l '"maybe"'); $was = Hash $file; Open $l 1020 660; $said = Said; Shot "one-bad-value-$l-1020"; $said | Set-Content "C:\Host\out\one-bad-value-$l.txt" -Encoding UTF8
    Check "[one bad value, $l] only that one is said to be at its default" ((Has $said 'Pref.DamagedTitle') -and $said -like "*$($words.'Pref.Name.Updates')*" -and $said -notlike "*$($words.'Pref.Name.Plan')*") $said
    Change-A-Preference; Close-Ordinarily; Check "[one bad value, $l] opened, a preference changed, closed: the file is the same byte for byte" ((Hash $file) -eq $was)
  }
  Case "held, $l" {
    Clean; Put $file (Mine $l); if ($l -eq 'ru') { Put $copy (Mine 'ru') }; $was = Hash $file
    $script:held = New-Object IO.FileStream $file, 'Open', 'ReadWrite', 'None'
    Open $l; $said = Said; Shot "held-$l-1280"; $said | Set-Content "C:\Host\out\held-$l.txt" -Encoding UTF8
    Check "[held, $l] the notice says another program uses it, and offers another try" ((Has $said 'Pref.HeldTitle', 'Pref.Held', 'Pref.NothingSaved') -and (By 'PreferencesTryAgain') -and -not (By 'PreferencesRepair')) $said
    Change-A-Preference; Press 'PreferencesTryAgain'; Shot "held-$l-again"; Check "[held, $l] while it is held another try says so" ((Texts $root) -contains $words.'Pref.StillNot')
    $script:held.Dispose(); $script:held = $null; Check "[held, $l] still the same byte for byte when it is let go" ((Hash $file) -eq $was)
    Press 'PreferencesTryAgain'; $said = Said; Shot "held-$l-free"; $now = Get-Content -Raw -Encoding UTF8 $file | ConvertFrom-Json
    if ($l -eq 'ru') { Check '[held, ru] with a good copy the change made meanwhile is saved into it and everything else stays' ($said -eq '' -and $now.RestorePointBeforeChanges -eq $true -and $now.Outcome -eq 'maximum-performance' -and $now.FromANewerMesura.kept -eq 1) }
    else { Check '[held, en] without a copy nothing of the window is saved, and a restart is asked for' ((Hash $file) -eq $was -and (Has $said 'Pref.RestartTitle', 'Pref.RestartHow')) $said }
    Close-Ordinarily; Open $l; Check "[held, $l] the next start reads it and says nothing" ((Said) -eq '' -and (Get-Content -Raw -Encoding UTF8 $file | ConvertFrom-Json).Outcome -eq 'maximum-performance')
  }
  Case "damaged with a held copy, $l" {
    Clean; Put $file '{ half'; Put $copy (Mine $l); $was = Hash $file; $wasCopy = Hash $copy; $script:held = New-Object IO.FileStream $copy, 'Open', 'ReadWrite', 'None'
    Open 'en' 1020 660; $said = Said; Shot "copy-held-$l";   # neither file can be read, so the chosen language isn't known either: the window is in the language of Windows, which is English here
    Check "[damaged with a held copy, $l] the notice names the copy as what can't be opened" ((Has $said 'Pref.HeldTitle', 'Pref.HeldDamaged') -and -not (By 'PreferencesRepair')) $said
    $script:held.Dispose(); $script:held = $null; Press 'PreferencesTryAgain'; $said = Said
    Check "[damaged with a held copy, $l] once it can be read a restart is asked for, and both files are the same byte for byte" ((Has $said 'Pref.RestartTitle') -and (Hash $file) -eq $was -and (Hash $copy) -eq $wasCopy) $said
  }
  Case "put back with one bad value, $l" {
    Clean; Put $file '{ half'; Open 'en'; Put $file (Mine $l '"maybe"'); $was = Hash $file; Press 'PreferencesRepair'; $said = Said; Shot "put-back-$l"
    Check "[put back with one bad value, $l] Repair doesn't write the defaults over it and asks for a restart" ((Has $said 'Pref.RestartTitle') -and (Hash $file) -eq $was) $said
    Close-Ordinarily; Open $l; $said = Said; Check "[put back with one bad value, $l] the next start reads the rest of it" ($said -like "*$($words.'Pref.Name.Updates')*" -and $said -notlike "*$($words.'Pref.Name.Plan')*") $said
  }
  Case "gone, $l" {
    Clean; Put $copy (Mine $l); Open $l; $said = Said; Shot "gone-$l"; $said | Set-Content "C:\Host\out\gone-$l.txt" -Encoding UTF8
    Check "[gone, $l] the values come back from the copy and the notice says so" (Has $said 'Pref.CameBackTitle', 'Pref.CameBack') $said
  }
}
Case 'read only' {
  Clean; Put $file (Mine 'en'); $was = Hash $file; Open 'en'
  $acl = Get-Acl $file; $deny = New-Object Security.AccessControl.FileSystemAccessRule ([Security.Principal.WindowsIdentity]::GetCurrent().Name, 'Write,Delete', 'Deny'); $dirAcl = Get-Acl $setup
  $dirDeny = New-Object Security.AccessControl.FileSystemAccessRule ([Security.Principal.WindowsIdentity]::GetCurrent().Name, 'CreateFiles,DeleteSubdirectoriesAndFiles', 'Deny'); $a2 = Get-Acl $setup; $a2.AddAccessRule($dirDeny); Set-Acl $setup $a2; $a1 = Get-Acl $file; $a1.AddAccessRule($deny); Set-Acl $file $a1
  try { Change-A-Preference; $said = Said; Shot 'save-refused' } finally { $a1.RemoveAccessRule($deny) | Out-Null; Set-Acl $file $a1; $a2.RemoveAccessRule($dirDeny) | Out-Null; Set-Acl $setup $a2 }
  Check '[a save that Windows refuses] the file is whole and the same, and the window says the change was not saved' ((Hash $file) -eq $was -and (Has $said 'Pref.NotSavedTitle')) $said
  Press 'PreferencesTryAgain'; Check '[a save that Windows refuses] another try saves it' ((Said) -eq '' -and (Get-Content -Raw $file | ConvertFrom-Json).RestorePointBeforeChanges -eq $true)
}
Check 'no temporary file is left' (@(Get-ChildItem $setup -Filter '*mesura-tmp*').Count -eq 0)
Say "== done $(Get-Date -Format s)"
