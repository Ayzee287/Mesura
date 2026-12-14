# Starts Mesura (never elevated, so no UAC prompt), walks its pages with UI Automation (navigation only: nothing is applied, installed or
# changed) and saves one PNG per page. Used for design review and for checking the window at other sizes.
#
#   powershell -ExecutionPolicy Bypass -File tools\shoot-app.ps1 -Exe <Mesura.exe> -Out <folder> [-Lang en|ru] [-Width 1280 -Height 860] [-Pages Setup,Tweaks,...]
param(
  [Parameter(Mandatory = $true)][string]$Exe,
  [Parameter(Mandatory = $true)][string]$Out,
  [ValidateSet('en', 'ru')][string]$Lang = 'en',
  [int]$Width = 0,
  [int]$Height = 0,
  [string[]]$Pages = @('Setup', 'Tweaks', 'Debloat', 'Firmware', 'Apps', 'Profiles', 'SystemInfo', 'Activity', 'Settings', 'Configurations', 'Activation'),
  [int]$Settle = 6,
  [int]$Scroll = -1,
  [int]$Wait = 1800,
  [string]$Rail = '',   # a string key (e.g. Impact.Experimental): on All settings, picks that category in the rail before the shot
  [string]$Hover = ''   # 'x,y' in window pixels: puts the pointer there before each shot (the interactive light follows it)
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class MW {
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint f);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h, int x, int y, int w, int hh, bool repaint);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
}
"@
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$strings = Get-Content -Raw -Encoding UTF8 (Join-Path $repo "src\Mesura.App\Localization\$Lang.json") | ConvertFrom-Json
$A = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]
New-Item -ItemType Directory -Force -Path $Out | Out-Null
if (Get-Process Mesura -ErrorAction SilentlyContinue) { throw 'Mesura is running; close it first.' }
$env:MESURA_PREVIEW_LANGUAGE = $Lang
$p = Start-Process -FilePath $Exe -ArgumentList '--no-elevate' -PassThru
Remove-Item Env:MESURA_PREVIEW_LANGUAGE -ErrorAction SilentlyContinue
try {
  $d = (Get-Date).AddSeconds(40); while ($p.MainWindowHandle -eq 0 -and (Get-Date) -lt $d) { Start-Sleep -Milliseconds 300; $p.Refresh() }
  $h = $p.MainWindowHandle
  if ($Width -gt 0) { [MW]::MoveWindow($h, 40, 20, $Width, $Height, $true) | Out-Null }
  Start-Sleep -Seconds $Settle
  $root = $A::FromHandle($h)
  function Find-Named([string]$name) {
    $c = New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name)
    @($root.FindAll($TS::Descendants, $c)) | Select-Object -First 1
  }
  function Shot([string]$file) {
    $r = New-Object MW+RECT; [MW]::GetWindowRect($h, [ref]$r) | Out-Null
    $bmp = New-Object System.Drawing.Bitmap ($r.Right - $r.Left), ($r.Bottom - $r.Top)
    $g = [System.Drawing.Graphics]::FromImage($bmp); $hdc = $g.GetHdc(); [MW]::PrintWindow($h, $hdc, 2) | Out-Null; $g.ReleaseHdc($hdc); $g.Dispose()
    $bmp.Save($file, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
  }
  $map = @{ Welcome = 'Nav.Home'; Setup = 'Nav.Optimize'; Tweaks = 'Nav.Tweaks'; Debloat = 'Nav.Debloat'; Apps = 'Nav.Apps'; Backups = 'Nav.Backups'; Profiles = 'Nav.Backups'; SystemInfo = 'Nav.SystemInfo'
            Activity = 'Nav.Activity'; Firmware = 'Nav.Firmware'; Graphics = 'Nav.Graphics'; Settings = 'Nav.Settings'; Configurations = 'Nav.Backups'; Activation = 'Nav.Activation' }
  $i = 0
  foreach ($page in ($Pages -join ',').Split(',')) {
    $i++
    $key = $map[$page]; $label = $strings.$key
    if (-not $label) { Write-Host "skip $page (no string $key)"; continue }
    $more = $page -in 'Configurations', 'Profiles', 'Backups', 'Settings'
    # The More button is the one named "More" that can be toggled: in Russian the start page's "Also" label has the same word, and it cannot.
    if ($more) { $c = New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $strings.'Nav.More'); $mb = @($root.FindAll($TS::Descendants, $c)) | Where-Object { $_.GetCurrentPropertyValue([System.Windows.Automation.AutomationElement]::IsTogglePatternAvailableProperty) } | Select-Object -First 1; if ($mb) { $mb.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle(); Start-Sleep -Milliseconds 500 } }
    $item = $null
    $deadline = (Get-Date).AddSeconds(5)
    $kind = if ($page -eq 'Welcome') { $CT::Button } else { $CT::RadioButton }   # the logo (home) is a button, the dock's pages are radio buttons
    while (-not $item -and (Get-Date) -lt $deadline) {
      $c = New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $label)
      $item = @($root.FindAll($TS::Descendants, $c)) | Where-Object { $_.Current.ControlType -eq $kind } | Select-Object -First 1
      if (-not $item) { $item = @([System.Windows.Automation.AutomationElement]::RootElement.FindAll($TS::Descendants, $c)) | Where-Object { $_.Current.ControlType -eq $kind } | Select-Object -First 1 }
      if (-not $item) { Start-Sleep -Milliseconds 300 }
    }
    if (-not $item) { Write-Host "skip $page (no nav item '$label')"; continue }
    if ($page -eq 'Welcome') { $item.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    else { $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
    Start-Sleep -Milliseconds $Wait
    if ($page -eq 'Configurations') { $tab = Find-Named $strings.'Backups.TabSettings'; if ($tab) { $tab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds $Wait } }
    elseif ($page -in 'Backups', 'Profiles') { $tab = Find-Named $strings.'Backups.TabSetup'; if ($tab) { $tab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds $Wait } }
    if ($Rail -and $page -eq 'Tweaks') { $rl = @($root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $strings.$Rail)))) | Where-Object { $_.Current.ControlType -eq $CT::RadioButton } | Select-Object -First 1; if ($rl) { $rl.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds $Wait } else { Write-Host "no rail item '$($strings.$Rail)'" } }
    if ($Scroll -ge 0) {
      # Scrolls the page's own scroll viewer (the first visible one that scrolls vertically) to a percentage, to see below the fold.
      $c = New-Object System.Windows.Automation.PropertyCondition($A::IsScrollPatternAvailableProperty, $true)
      $viewer = @($root.FindAll($TS::Descendants, $c)) | Where-Object { -not $_.Current.IsOffscreen -and $_.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern).Current.VerticallyScrollable -and $_.Current.BoundingRectangle.Width -gt 600 } | Select-Object -First 1
      if ($viewer) { $viewer.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern).SetScrollPercent(-1, $Scroll); Start-Sleep -Milliseconds 700 }
    }
    if ($Hover) {
      $xy = $Hover.Split(','); $r = New-Object MW+RECT; [MW]::GetWindowRect($h, [ref]$r) | Out-Null
      [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point ($r.Left + [int]$xy[0]), ($r.Top + [int]$xy[1])
      Start-Sleep -Milliseconds 120
      [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point ($r.Left + [int]$xy[0] + 6), ($r.Top + [int]$xy[1] + 4)
      Start-Sleep -Milliseconds 900
    }
    $file = Join-Path $Out ("{0:00}-{1}-{2}.png" -f $i, $page.ToLower(), $Lang)
    Shot $file
    Write-Host "saved $file"
  }
}
finally {
  Get-Process Mesura -ErrorAction SilentlyContinue | Stop-Process -Force
}
