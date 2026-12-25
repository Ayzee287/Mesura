# Inside Windows Sandbox: the app's own update flow between two REAL builds (tools\e2e-update.ps1 -Staged), driven through the window with UI Automation:
# the older build (a\) is installed per user into a folder with spaces and Cyrillic, started against a local update server that serves the SIGNED manifest and the newer package (b\)
# staged on the host by tools\e2e-update-stage.ps1 (folders ok, tamper, fail beside the packages as staged\), and
#   happy      "View update", "Install and restart", the installer runs, the newer build is installed and registered, the data is kept;
#   tampered   a manifest edited after signing is refused and nothing is installed;
#   corrupt    a damaged download fails the SHA-256 check and nothing is installed;
#   offline    no network: the app says so and stays as it was;
#   rollback   a package whose install fails after copying: the older build comes back.
# The Sandbox desktop is elevated (UAC off); the update is per user, so no prompt is involved. Everything is thrown away with the Sandbox.
# For all users: update-flow-allusers.ps1 sets $allUsersFlow and runs this file.
. 'C:\Host\tools\sandbox\inside\common.ps1'
$scopeSwitch = if ($allUsersFlow) { '-AllUsers' } else { '' }
Say "== update-flow$(if ($allUsersFlow) { '-allusers' }) $(Get-Date -Format s) on $env:COMPUTERNAME as $env:USERNAME (admin: $(Is-Admin))"
$old = Split-Path (Package 'older'); $new = Split-Path (Package 'newer')
Remove-All
# An update for all users starts an updater with administrator rights, which Mesura refuses on the Sandbox's own root folder (seen 2026-12-19: "The updater didn't start. Nothing was changed.").
if ($allUsersFlow) { Set-StandardRoot }
$flowReport = 'C:\Host\out\e2e-update.txt'   # not $report: variable names are case-insensitive and common.ps1 keeps its report path in $script:Report (the verdicts went to the wrong file until 2026-12-19)
Remove-Item $flowReport -ErrorAction SilentlyContinue
$work = 'C:\Work\update-flow'
New-Item -ItemType Directory -Force $work | Out-Null
# e2e-update.ps1 finds the window's texts under <repo>\src\Mesura.App\Localization, and only tools\ is shared with the Sandbox: a working copy of tools\ with the two texts beside it
# (the packages folder carries them as strings\en.json and strings\ru.json).
$repoCopy = 'C:\Work\repo'
New-Item -ItemType Directory -Force "$repoCopy\src\Mesura.App\Localization" | Out-Null
Copy-Item 'C:\Host\tools' "$repoCopy\tools" -Recurse -Force
Copy-Item 'C:\Host\packages\strings\*.json' "$repoCopy\src\Mesura.App\Localization" -Force
Check 'the window texts were provided (en.json and ru.json)' ((Test-Path "$repoCopy\src\Mesura.App\Localization\en.json") -and (Test-Path "$repoCopy\src\Mesura.App\Localization\ru.json")) ''
# A file scenarios.txt beside the packages names the scenarios to run (comma separated); without it all five run.
$scenarios = @('happy', 'tampered', 'corrupt', 'offline', 'rollback')
$only = @(Get-Content 'C:\Host\packages\scenarios.txt' -ErrorAction SilentlyContinue | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
if ($only.Count -gt 0) { $scenarios = $only }
# The script runs through an encoded command that writes the error AND its position when it dies (a bare "null-valued expression" says nothing about where).
$code = @"
try { & '$repoCopy\tools\e2e-update.ps1' -Old '$old' -New '$new' -Staged 'C:\Host\packages\staged' -Work '$work' -Report '$flowReport' -Scenario $(($scenarios | ForEach-Object { "'$_'" }) -join ',') $scopeSwitch }
catch { (`$_ | Out-String), `$_.InvocationInfo.PositionMessage, `$_.ScriptStackTrace | Add-Content 'C:\Host\out\e2e-update-trace.txt' }
"@
$encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code))
$p = Start-Process powershell -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-EncodedCommand', $encoded) -PassThru -RedirectStandardOutput 'C:\Host\out\e2e-update-console.txt' -RedirectStandardError 'C:\Host\out\e2e-update-err.txt' -WindowStyle Hidden
$done = $p.WaitForExit(40 * 60000)
if (-not $done) { try { $p.Kill() } catch { } }
$lines = @(Get-Content $flowReport -ErrorAction SilentlyContinue)
$fail = @($lines | Where-Object { $_ -match '^\s*FAIL' }); $pass = @($lines | Where-Object { $_ -match '^\s*PASS' }); $skip = @($lines | Where-Object { $_ -match '^\s*SKIP' })
Info 'e2e-update' ("finished: $done; $($pass.Count) PASS, $($fail.Count) FAIL, $($skip.Count) SKIP")
foreach ($f in $fail) { Say "      $f" }
Check 'e2e-update finished' $done ''
Check 'e2e-update has no FAIL' ($fail.Count -eq 0) ''
# A scenario passed when it has PASS lines and NO FAIL or SKIP line of its own. Until 2026-12-18 one PASS line was enough, and a rollback with two FAILs was announced as passed (S0-06).
foreach ($s in $scenarios) {
  $p1 = @($pass | Where-Object { $_ -match "\[$s\]" }).Count; $f1 = @($fail | Where-Object { $_ -match "\[$s\]" }).Count; $s1 = @($skip | Where-Object { $_ -match "\[$s\]" }).Count
  Check "scenario '$s' passed" ($p1 -gt 0 -and $f1 -eq 0 -and $s1 -eq 0) "$p1 PASS, $f1 FAIL, $s1 SKIP"
  # happy and rollback name every condition that must have been shown (tools\e2e-update.ps1, $mandatory): a check that never ran fails them too.
  if ($s -in 'happy', 'rollback') { Check "scenario '$s': every mandatory condition was checked and holds" (@($pass | Where-Object { $_ -match "\[$s\] VERDICT" }).Count -eq 1) '' }
}
Check 'the script did not die half way (no trace file)' (-not (Test-Path 'C:\Host\out\e2e-update-trace.txt')) ''
# Does the rollback check notice a broken rollback? Each run breaks one thing on purpose; it must end with a failed VERDICT, and the condition that was broken must be among the FAILs.
if ($allUsersFlow) {
  $broken = [ordered]@{
    'no-failure'         = 'the failed install is recorded as failed and rolled back'
    'changed-file'       = 'every file of the install folder is what it was'
    'ghost-registration' = 'nothing is registered twice'
  }
  foreach ($b in $broken.Keys) {
    $r = "C:\Host\out\sabotage-$b.txt"
    $p = Start-Process powershell -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "$repoCopy\tools\e2e-update.ps1", '-Old', $old, '-New', $new, '-Staged', 'C:\Host\packages\staged', '-Work', "C:\Work\sabotage-$b", '-Report', $r, '-Scenario', 'rollback', '-AllUsers', '-Sabotage', $b) -PassThru -WindowStyle Hidden -RedirectStandardOutput "C:\Host\out\sabotage-$b-console.txt" -RedirectStandardError "C:\Host\out\sabotage-$b-err.txt"
    $null = $p.Handle; $ended = $p.WaitForExit(15 * 60000); if (-not $ended) { try { $p.Kill() } catch { } }
    $l = @(Get-Content $r -ErrorAction SilentlyContinue); $f = @($l | Where-Object { $_ -match '^\s*FAIL' })
    Check "broken on purpose ($b): the run ends as failed, with a failed VERDICT and the broken condition named" ($ended -and $p.ExitCode -eq 1 -and @($f | Where-Object { $_.Contains('[rollback] VERDICT') }).Count -eq 1 -and @($f | Where-Object { $_.Contains($broken[$b]) -and -not $_.Contains('VERDICT') }).Count -eq 1) "finished $ended, exit $($p.ExitCode), $($f.Count) FAIL"
  }
}
Say "== done $(Get-Date -Format s)"
