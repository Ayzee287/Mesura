# The catalog's entries read with Windows' own tools (the registry, the task scheduler, powercfg), never with Mesura's reading. Dot-sourced by catalog-ops and backup-roundtrip.
# Needs windows.catalog.json beside packages.json (a copy of src\Mesura.Core\Windows\windows.catalog.json of the same commit).
# The file has comment lines and trailing commas, which this PowerShell's reader doesn't take.
$catalog = (((Get-Content -Raw -Encoding UTF8 'C:\Host\packages\windows.catalog.json') -replace '(?m)^\s*//.*$', '') -replace ',(\s*[}\]])', '$1' | ConvertFrom-Json).operations

function Open-Key([string]$hive, [string]$path, [bool]$write) {
  $root = if ($hive -eq 'HKLM') { [Microsoft.Win32.Registry]::LocalMachine } else { [Microsoft.Win32.Registry]::CurrentUser }
  if ($write) { $root.CreateSubKey($path) } else { $root.OpenSubKey($path) }
}
function Read-Value($t) {
  $key = Open-Key $t.Hive $t.Path $false
  if ($null -eq $key) { return 'not there' }
  try {
    if ($key.GetValueNames() -notcontains $t.Name) { return 'not there' }
    $kind = $key.GetValueKind($t.Name); $value = $key.GetValue($t.Name, $null, 'DoNotExpandEnvironmentNames')
    if ($kind -eq 'DWord') { $value = [BitConverter]::ToUInt32([BitConverter]::GetBytes([int]$value), 0) }
    "${kind}:$value"
  } finally { $key.Close() }
}
function Targets($op) {
  foreach ($r in @($op.registry | Where-Object { $_ })) {
    [pscustomobject]@{ Op = $op.id; Hive = $r.hive; Path = $r.path; Name = "$($r.name)"; Type = $r.type; Value = $r.value; ClearBits = $r.clearBits; SetBits = $r.setBits; AbsentMatches = [bool]$r.absentMatches }
  }
  foreach ($r in @($op.registryEach | Where-Object { $_ })) {
    $parent = $r.pathPattern -replace '\\\*$', ''
    foreach ($k in @(Get-ChildItem "Registry::HKEY_LOCAL_MACHINE\$parent" -ErrorAction SilentlyContinue)) {
      [pscustomobject]@{ Op = $op.id; Hive = 'HKLM'; Path = "$parent\$($k.PSChildName)"; Name = $r.name; Type = $r.type; Value = $r.value; ClearBits = $null; SetBits = $null; AbsentMatches = $false }
    }
  }
}
# Services, tasks and plan settings as text, read with the registry, the task scheduler and powercfg.
function Read-Other($op) {
  $lines = @()
  foreach ($s in @($op.services | Where-Object { $_ })) { $lines += "$($s.name)=$((Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\$($s.name)" -Name Start -ErrorAction SilentlyContinue).Start)" }
  foreach ($t in @($op.tasks | Where-Object { $_ })) { $lines += "$(Split-Path $t.path -Leaf)=$((Get-ScheduledTask -TaskPath "$(Split-Path $t.path)\" -TaskName (Split-Path $t.path -Leaf) -ErrorAction SilentlyContinue).Settings.Enabled)" }
  foreach ($p in @($op.powerSettings | Where-Object { $_ })) {
    # The two "0x" numbers at the end are the AC and the DC value, whatever the display language.
    $hex = @(powercfg.exe /qh SCHEME_CURRENT $p.subgroup $p.setting 2>$null | Select-String '0x[0-9a-f]{8}\s*$' | ForEach-Object { $_.Matches[0].Value.Trim() })
    $lines += "$($p.setting.Substring(0, 8))=$(if ($hex.Count -ge 2) { $hex[-2] + '/' + $hex[-1] } else { 'none' })"
  }
  $lines -join '; '
}
