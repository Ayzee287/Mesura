# Dot-sourced inside Windows Sandbox: small unsigned stand-ins with the package names of real apps (Windows 11 takes them with -AllowUnsigned). The Sandbox has none of the apps the catalog removes.
# Windows' own package writer (AppxPackaging.dll), so that no SDK is needed.
Add-Type -TypeDefinition @'
using System; using System.IO; using System.Runtime.InteropServices; using System.Runtime.InteropServices.ComTypes;
public static class StandIn {
  [ComImport, Guid("5842a140-ff9f-4166-8f5c-62f5b7b0c781")] class AppxFactory { }
  [StructLayout(LayoutKind.Sequential)] struct Settings { public int ForceZip32; public IntPtr HashMethod; }
  [ComImport, Guid("beb94909-e451-438b-b5a7-d79e767b75d8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IAppxFactory { IAppxPackageWriter CreatePackageWriter(IStream output, ref Settings settings); }
  [ComImport, Guid("9099e33b-246f-41e4-881a-008eb613f858"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IAppxPackageWriter { void AddPayloadFile([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string type, int compression, IStream input); void Close(IStream manifest); }
  [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, PreserveSig = false)] static extern void SHCreateStreamOnFileEx(string file, uint mode, uint attributes, bool create, IntPtr template, out IStream stream);
  [DllImport("urlmon.dll", CharSet = CharSet.Unicode, PreserveSig = false)] static extern void CreateUri(string uri, uint flags, IntPtr reserved, out IntPtr result);
  static IStream Open(string path) { IStream s; SHCreateStreamOnFileEx(path, 0, 0, false, IntPtr.Zero, out s); return s; }
  public static void Pack(string manifest, string[] files, string output) {
    IStream target; SHCreateStreamOnFileEx(output, 0x1001 | 0x10, 0x80, true, IntPtr.Zero, out target);
    var settings = new Settings { ForceZip32 = 1 }; CreateUri("http://www.w3.org/2001/04/xmlenc#sha256", 1, IntPtr.Zero, out settings.HashMethod);
    var writer = ((IAppxFactory)new AppxFactory()).CreatePackageWriter(target, ref settings);
    foreach (var f in files) writer.AddPayloadFile(Path.GetFileName(f), f.EndsWith(".png") ? "image/png" : "application/octet-stream", 0, Open(f));
    writer.Close(Open(manifest)); target.Commit(0); Marshal.ReleaseComObject(writer); Marshal.ReleaseComObject(target);
  }
}
'@
$work = Join-Path $env:TEMP 'stand-ins'; New-Item -ItemType Directory -Force $work | Out-Null
$png = Join-Path $work 'logo.png'
[IO.File]::WriteAllBytes($png, [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=='))
$exe = Join-Path $work 'standin.exe'; Copy-Item "$env:WINDIR\System32\whoami.exe" $exe
function New-StandIn([string]$name) {
  $manifest = Join-Path $work "$name.xml"; $out = Join-Path $work "$name.msix"
  [IO.File]::WriteAllText($manifest, @"
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10" xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10" xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities" IgnorableNamespaces="uap rescap">
  <Identity Name="$name" Publisher="CN=AppModelSamples, OID.2.25.311729368913984317654407730594956997722=1" Version="1.0.0.0" ProcessorArchitecture="x64" />
  <Properties><DisplayName>Stand-in</DisplayName><PublisherDisplayName>Mesura test</PublisherDisplayName><Logo>logo.png</Logo></Properties>
  <Dependencies><TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.22000.0" MaxVersionTested="10.0.26100.0" /></Dependencies>
  <Resources><Resource Language="en-us" /></Resources>
  <Applications><Application Id="App" Executable="standin.exe" EntryPoint="Windows.FullTrustApplication">
    <uap:VisualElements DisplayName="Stand-in" Description="Stand-in" BackgroundColor="transparent" Square150x150Logo="logo.png" Square44x44Logo="logo.png" /></Application></Applications>
  <Capabilities><rescap:Capability Name="runFullTrust" /></Capabilities>
</Package>
"@)
  [StandIn]::Pack($manifest, @($png, $exe), $out); $out
}
