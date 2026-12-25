# Inside Windows Sandbox: product quality S-03, what bcdedit prints and what Mesura makes of it, on a real Windows boot store (the sandbox's own, thrown away).
#   1. English: bcdedit /enum {current} as Windows prints it; then the three timer/hypervisor elements set; Mesura's preview, apply, the store after, Undo, the store after
#      (the store must come back exactly, including hypervisorlaunchtype Auto, which a false "absent" before-image would delete on Undo)
#   2. Russian: the ru-RU language pack, then bcdedit's own message table and string table read from its en-US and ru-RU .mui files side by side (what a Russian
#      bcdedit prints for the element names and for Yes/No), and an attempt to make bcdedit itself print Russian in this session
# Nothing is guessed: what could not run is reported as such.
. 'C:\Host\tools\sandbox\inside\common.ps1'
$ErrorActionPreference = 'Continue'
Say "== bcd-language $(Get-Date -Format s) on $env:COMPUTERNAME as $env:USERNAME (admin: $(Is-Admin))"
$cli = Join-Path 'C:\Host\packages' $packages.cli
$work = 'C:\Host\out\s03'; New-Item -ItemType Directory -Force $work | Out-Null
function Mesura([string[]]$arguments, [int]$timeoutSec = 600) {
  $psi = New-Object Diagnostics.ProcessStartInfo $cli
  $psi.Arguments = ($arguments -join ' ')
  $psi.RedirectStandardOutput = $true; $psi.RedirectStandardError = $true; $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
  $p = [Diagnostics.Process]::Start($psi)
  $o = $p.StandardOutput.ReadToEndAsync(); $e = $p.StandardError.ReadToEndAsync()
  if (-not $p.WaitForExit($timeoutSec * 1000)) { try { Stop-Process -Id $p.Id -Force } catch { }; return [pscustomobject]@{ Exit = -1; Text = 'TIMEOUT' } }
  [pscustomobject]@{ Exit = $p.ExitCode; Text = (($o.Result + "`n" + $e.Result).Trim()) }
}
function Bcd([string]$file) {
  $o = cmd /c 'bcdedit /enum {current} 2>&1' | Out-String
  $code = $LASTEXITCODE
  Set-Content -Path "$work\$file" -Value $o -Encoding utf8
  [pscustomobject]@{ Exit = $code; Text = $o }
}
function Element([string]$text, [string]$name) { $m = [regex]::Match($text, "(?m)^$name\s{2,}(\S.*?)\s*$"); if ($m.Success) { $m.Groups[1].Value } else { '<absent>' } }

# ---- 1. English ---------------------------------------------------------------------------------------------------------------------------------------------
$b0 = Bcd 'bcd-0-start.txt'
Info '[1] bcdedit /enum {current}, exit' "$($b0.Exit)"
Check '[1] the listing has the line Mesura now requires: identifier {current}' ($b0.Text -match '(?m)^identifier\s{2,}\{current\}\s*$')
Info '[1] at start' ("useplatformclock={0}; disabledynamictick={1}; hypervisorlaunchtype={2}" -f (Element $b0.Text 'useplatformclock'), (Element $b0.Text 'disabledynamictick'), (Element $b0.Text 'hypervisorlaunchtype'))
$null = cmd /c 'bcdedit /set {current} useplatformclock true 2>&1'
$null = cmd /c 'bcdedit /set {current} disabledynamictick yes 2>&1'
$null = cmd /c 'bcdedit /set {current} hypervisorlaunchtype auto 2>&1'
$b1 = Bcd 'bcd-1-set.txt'
$set = "useplatformclock={0}; disabledynamictick={1}; hypervisorlaunchtype={2}" -f (Element $b1.Text 'useplatformclock'), (Element $b1.Text 'disabledynamictick'), (Element $b1.Text 'hypervisorlaunchtype')
Info '[1] after setting three elements by hand' $set
$ops = 'cpu.platform-clock-default,cpu.dynamic-tick-default,security.hypervisor-off'
$pv = Mesura @('windows', 'apply', '--id', $ops)
Set-Content "$work\mesura-preview.txt" $pv.Text -Encoding utf8
Info '[1] Mesura preview' (($pv.Text -split "`r?`n" | Where-Object { $_ -match 'platform|dynamic|hypervisor|clock|tick' } | Select-Object -First 8) -join ' / ')
$ap = Mesura @('windows', 'apply', '--id', $ops, '--apply')
Set-Content "$work\mesura-apply.txt" $ap.Text -Encoding utf8
Info '[1] Mesura apply, exit' "$($ap.Exit)"
$run = [regex]::Match($ap.Text, 'history run (\S+?)\.?\s*$', 'Multiline').Groups[1].Value
Info '[1] run' $run
$b2 = Bcd 'bcd-2-applied.txt'
$applied = "useplatformclock={0}; disabledynamictick={1}; hypervisorlaunchtype={2}" -f (Element $b2.Text 'useplatformclock'), (Element $b2.Text 'disabledynamictick'), (Element $b2.Text 'hypervisorlaunchtype')
Info '[1] after Mesura applied' $applied
Check '[1] apply removed the two timer elements and turned the hypervisor off' ($applied -eq 'useplatformclock=<absent>; disabledynamictick=<absent>; hypervisorlaunchtype=Off') $applied
if ($run) {
  $rv = Mesura @('windows', 'revert', '--run', $run, '--apply')
  Set-Content "$work\mesura-revert.txt" $rv.Text -Encoding utf8
  Info '[1] Mesura undo, exit' "$($rv.Exit)"
  $b3 = Bcd 'bcd-3-reverted.txt'
  $back = "useplatformclock={0}; disabledynamictick={1}; hypervisorlaunchtype={2}" -f (Element $b3.Text 'useplatformclock'), (Element $b3.Text 'disabledynamictick'), (Element $b3.Text 'hypervisorlaunchtype')
  Info '[1] after Undo' $back
  Check '[1] Undo put back exactly what was there (Yes, Yes, Auto)' ($back -eq $set) $back
} else { Check '[1] the apply was recorded (a run id to undo)' $false }

# ---- 2. Russian ---------------------------------------------------------------------------------------------------------------------------------------------
Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class S03Mui {
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
  [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);
  [DllImport("kernel32.dll")] static extern IntPtr LoadResource(IntPtr module, IntPtr info);
  [DllImport("kernel32.dll")] static extern IntPtr LockResource(IntPtr data);
  [DllImport("kernel32.dll")] static extern uint SizeofResource(IntPtr module, IntPtr info);
  static byte[] Bytes(IntPtr h, int name, int type) {
    var r = FindResource(h, (IntPtr)name, (IntPtr)type); if (r == IntPtr.Zero) return null;
    var size = (int)SizeofResource(h, r); var b = new byte[size]; Marshal.Copy(LockResource(LoadResource(h, r)), b, 0, size); return b;
  }
  static string Clean(string s) { return s.TrimEnd('\0').Replace("\r", "\\r").Replace("\n", "\\n"); }
  // id -> text for the message table (type 11, name 1) and the string tables (type 6) of a .mui or .exe, read as data.
  public static SortedDictionary<string, string> Read(string path) {
    var all = new SortedDictionary<string, string>();
    var h = LoadLibraryEx(path, IntPtr.Zero, 0x2 | 0x20); if (h == IntPtr.Zero) { all["error"] = "LoadLibraryEx " + Marshal.GetLastWin32Error(); return all; }
    var m = Bytes(h, 1, 11);
    if (m != null) {
      int blocks = BitConverter.ToInt32(m, 0);
      for (int i = 0; i < blocks; i++) {
        int low = BitConverter.ToInt32(m, 4 + i * 12), high = BitConverter.ToInt32(m, 8 + i * 12), pos = BitConverter.ToInt32(m, 12 + i * 12);
        for (int id = low; id <= high; id++) {
          int len = BitConverter.ToUInt16(m, pos), flags = BitConverter.ToUInt16(m, pos + 2);
          var text = flags == 1 ? Encoding.Unicode.GetString(m, pos + 4, len - 4) : Encoding.ASCII.GetString(m, pos + 4, len - 4);
          all["M" + id.ToString("X8")] = Clean(text); pos += len;
        }
      }
    }
    for (int block = 1; block <= 4096; block++) {
      var s = Bytes(h, block, 6); if (s == null) continue;
      int pos = 0;
      for (int k = 0; k < 16 && pos + 2 <= s.Length; k++) {
        int len = BitConverter.ToUInt16(s, pos); pos += 2;
        if (len > 0) { all["S" + ((block - 1) * 16 + k).ToString("D5")] = Clean(Encoding.Unicode.GetString(s, pos, len * 2)); pos += len * 2; }
      }
    }
    return all;
  }
}
'@
$enMui = Join-Path $env:WINDIR 'System32\en-US\bcdedit.exe.mui'
$ruMui = Join-Path $env:WINDIR 'System32\ru-RU\bcdedit.exe.mui'
Info '[2] en-US bcdedit.exe.mui present' "$(Test-Path $enMui)"
if (-not (Test-Path $ruMui)) {
  $t0 = Get-Date
  try { Install-Language -Language ru-RU -ErrorAction Stop | Out-Null; Info '[2] Install-Language ru-RU' "finished in $([int]((Get-Date) - $t0).TotalMinutes) min" }
  catch { Info '[2] Install-Language ru-RU failed' $_.Exception.Message }
}
Check '[2] ru-RU bcdedit.exe.mui present (the Russian language pack is in this Windows)' (Test-Path $ruMui)
if ((Test-Path $enMui) -and (Test-Path $ruMui)) {
  $en = [S03Mui]::Read($enMui); $ru = [S03Mui]::Read($ruMui)
  $lines = foreach ($k in $en.Keys) { "{0}`t{1}`t{2}" -f $k, $en[$k], $(if ($ru.ContainsKey($k)) { $ru[$k] } else { '<none>' }) }
  $lines | Set-Content "$work\bcdedit-mui-en-ru.tsv" -Encoding utf8
  Info '[2] resources read' "en $($en.Count), ru $($ru.Count) (bcdedit-mui-en-ru.tsv)"
  foreach ($word in 'identifier', 'useplatformclock', 'disabledynamictick', 'hypervisorlaunchtype', 'Yes', 'No', 'Auto', 'Off', 'Windows Boot Loader') {
    $hit = $lines | Where-Object { ($_ -split "`t")[1] -ceq $word } | Select-Object -First 2
    if ($hit) { foreach ($h in $hit) { $c = $h -split "`t"; Info "[2] '$word'" ("{0}: en '{1}' -> ru '{2}'" -f $c[0], $c[1], $c[2]) } } else { Info "[2] '$word'" 'not a resource string of its own in bcdedit.exe.mui' }
  }
}
# Can this session make bcdedit itself print Russian? The display language is chosen at sign-in; this tries the per-user override without signing out.
try {
  Set-WinUILanguageOverride -Language ru-RU -ErrorAction Stop
  $b4 = Bcd 'bcd-4-after-override.txt'
  Check '[2] bcdedit printed Russian in this session after the override' ($b4.Text -match '[\u0400-\u04FF]') (($b4.Text -split "`r?`n" | Select-Object -First 4) -join ' / ')
} catch { Info '[2] Set-WinUILanguageOverride failed' $_.Exception.Message }
Say "== done $(Get-Date -Format s)"
