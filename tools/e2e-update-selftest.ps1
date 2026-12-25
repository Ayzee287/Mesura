# Does the verdict of tools\e2e-update.ps1 fail when it should? Reads that script's own list of mandatory conditions and its Verdict function, feeds them the report of a real run that passed,
# and then the same report with one thing wrong at a time: each condition left out, each condition turned into a FAIL, and a SKIP added. Every one of these must fail. Changes nothing on the PC.
#
#   powershell -ExecutionPolicy Bypass -File tools\e2e-update-selftest.ps1 -Report <e2e-update.txt of a passed run> [-AllUsers]
param(
  [Parameter(Mandatory = $true)][string]$Report,
  [switch]$AllUsers
)
$ErrorActionPreference = 'Stop'
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'e2e-update.ps1'), [ref]$null, [ref]$null)
$RealSource = $false
function Part([scriptblock]$which) { $found = @($ast.FindAll($which, $true)); if ($found.Count -ne 1) { throw "e2e-update.ps1 changed: $($found.Count) matches for $which" }; $found[0].Extent.Text }
Invoke-Expression (Part { $args[0] -is [Management.Automation.Language.AssignmentStatementAst] -and "$($args[0].Left)" -eq '$mandatory' })
Invoke-Expression (Part { $args[0] -is [Management.Automation.Language.ForEachStatementAst] -and "$($args[0].Condition)" -eq '@($mandatory.Keys)' })   # adds the scope's own condition
Invoke-Expression (Part { $args[0] -is [Management.Automation.Language.FunctionDefinitionAst] -and $args[0].Name -eq 'Verdict' })
function Check([string]$what, [bool]$ok, [string]$detail = '') { $script:got = $ok }
function Judge([string]$name, $lines) { $script:results = @($lines); $script:got = $null; Verdict $name; if ($null -eq $script:got) { throw "no verdict was given for $name" }; $script:got }
$real = @(Get-Content $Report -Encoding UTF8 | Where-Object { $_ -notmatch 'VERDICT' }); $missed = 0
foreach ($name in 'rollback', 'happy') {
  if (-not (Judge $name $real)) { $missed++; "WRONG  [$name] the report as it was does not pass" }
  foreach ($m in $mandatory[$name]) {
    if (Judge $name @($real | Where-Object { -not $_.Contains("[$name] $m") })) { $missed++; "WRONG  [$name] passes without: $m" }
    if (Judge $name @($real | ForEach-Object { if ($_.Contains("[$name] $m")) { $_ -replace '^PASS ', 'FAIL ' } else { $_ } })) { $missed++; "WRONG  [$name] passes although this failed: $m" }
  }
  if (Judge $name ($real + "SKIP  [$name] something")) { $missed++; "WRONG  [$name] passes with a SKIP" }
  "$name$(if ($AllUsers) { ', all users' }): $($mandatory[$name].Count) conditions, $(2 * $mandatory[$name].Count + 1) broken reports"
}
"$(if ($missed) { 'FAIL' } else { 'PASS' })  broken reports judged as passed: $missed"
exit [int]($missed -gt 0)
