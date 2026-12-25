# Reads and answers the Windows Installer's own windows in the install and update checks (dot-sourced by tools\e2e-update.ps1 and tools\sandbox\inside\installer-cancel.ps1).
#
# Win32, not UI Automation: on Windows 11 build 26100 UI Automation shows the texts and buttons of these windows as bare panes without an Invoke pattern, so a script that
# looks for text elements and buttons never sees the box and the installer waits on it forever (S0-09, 2026-12-18). Win32 gives each control its class, text and id.
# Only windows owned by the process name given (msiexec) are read or answered; a button is pressed by its window handle, never by screen coordinates.
if (-not ('MsiWin' -as [type])) {
  Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public sealed class MsiControl { public IntPtr Handle; public int Id; public string Class; public string Text; public bool Enabled; }
public sealed class MsiDialog { public IntPtr Handle; public int ProcessId; public string Class; public string Title; public List<MsiControl> Controls = new List<MsiControl>(); }
public static class MsiWin {
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc p, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
  [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, IntPtr w, StringBuilder l, uint flags, uint ms, out IntPtr r);
  [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
  [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
  static string ClassOf(IntPtr h) { var s = new StringBuilder(128); GetClassNameW(h, s, s.Capacity); return s.ToString(); }
  static string TextOf(IntPtr h) { var s = new StringBuilder(2048); IntPtr r; return SendMessageTimeoutW(h, 0x000D, (IntPtr)s.Capacity, s, 2, 1000, out r) == IntPtr.Zero ? "" : s.ToString(); }
  public static List<MsiDialog> Dialogs(int[] pids) {
    var wanted = new HashSet<int>(pids); var list = new List<MsiDialog>();
    EnumWindows((h, l) => {
      int pid; GetWindowThreadProcessId(h, out pid);
      if (wanted.Contains(pid) && IsWindowVisible(h)) {
        var d = new MsiDialog { Handle = h, ProcessId = pid, Class = ClassOf(h), Title = TextOf(h) };
        EnumChildWindows(h, (c, m) => { if (IsWindowVisible(c)) d.Controls.Add(new MsiControl { Handle = c, Id = GetDlgCtrlID(c), Class = ClassOf(c), Text = TextOf(c), Enabled = IsWindowEnabled(c) }); return true; }, IntPtr.Zero);
        list.Add(d);
      }
      return true;
    }, IntPtr.Zero);
    return list;
  }
  // What a press sends the dialog (WM_COMMAND with the button's own id and handle); Click (BM_CLICK) is the second way for a dialog that ignores it.
  public static void Press(IntPtr button) { PostMessageW(GetParent(button), 0x0111, (IntPtr)(GetDlgCtrlID(button) & 0xFFFF), button); }
  public static void Click(IntPtr button) { SetForegroundWindow(GetParent(button)); PostMessageW(button, 0x00F5, IntPtr.Zero, IntPtr.Zero); }
}
'@
}

function Get-MsiDialogs([string]$ProcessName = 'msiexec') {
  $ids = @(Get-Process $ProcessName -ErrorAction SilentlyContinue | ForEach-Object Id)
  if ($ids.Count -eq 0) { return }
  [MsiWin]::Dialogs([int[]]$ids)
}
function Get-MsiText($dialog) { (@($dialog.Controls | Where-Object { $_.Class -ne 'Button' -and $_.Text } | ForEach-Object { $_.Text.Trim() }) -join ' ').Trim() }
function Get-MsiButton($dialog, [string[]]$names) { @($dialog.Controls | Where-Object { $_.Class -eq 'Button' -and $_.Enabled -and $names -contains ($_.Text -replace '&', '') }) | Select-Object -First 1 }

# The box a package shows when one of its custom actions fails (error 1722), or $null. It is an ordinary message box: class #32770, one OK button.
function Get-MsiErrorBox([string]$ProcessName = 'msiexec', [string]$Pattern = 'problem with this Windows Installer package') {
  foreach ($d in Get-MsiDialogs $ProcessName) { if ($d.Class -eq '#32770' -and (Get-MsiText $d) -match $Pattern -and (Get-MsiButton $d 'OK')) { return $d } }
}
# Presses a button of a dialog and waits for that dialog to close. Returns how it closed, or '' when it is still there.
function Push-MsiButton($dialog, $button, [int]$Seconds = 5) {
  foreach ($way in 'Press', 'Click') {
    if ($way -eq 'Press') { [MsiWin]::Press($button.Handle) } else { [MsiWin]::Click($button.Handle) }
    $end = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $end) { if (-not [MsiWin]::IsWindow($dialog.Handle)) { return $way }; Start-Sleep -Milliseconds 100 }
  }
  ''
}
# Is a Windows Installer transaction still running on this PC (any product)? Deleting an install folder or starting another install before it ends proves nothing and breaks the next step (1618).
function Test-MsiBusy {
  try { $m = [System.Threading.Mutex]::OpenExisting('Global\_MSIExecute'); $m.Dispose(); $true }
  catch [System.UnauthorizedAccessException] { $true }
  catch { $false }
}
