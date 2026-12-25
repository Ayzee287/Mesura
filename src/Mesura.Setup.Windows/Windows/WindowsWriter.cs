using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Mesura.Core.Windows;
using Microsoft.Win32;

namespace Mesura.Setup.Windows.Windows;

/// <summary>
/// The one owner of the Windows configuration layer's side effects (vault D023, architecture §4.9): registry values
/// under HKCU and HKLM, a service's <c>Start</c> value, and four fixed system tools run from System32 — <c>dism.exe</c>
/// to turn an optional feature on or off, <c>powercfg.exe</c> to install a built-in power scheme, make one active, and
/// set a power setting's AC value (<c>/setacvalueindex</c>, then <c>/setactive SCHEME_CURRENT</c> so it takes effect),
/// <c>schtasks.exe /Change /TN &lt;task&gt; /ENABLE|/DISABLE</c> for one of Windows' own scheduled tasks, and
/// <c>netsh.exe interface tcp set global &lt;name&gt;=&lt;value&gt;</c> for an allowed global TCP/IP setting (quality pass,
/// 2026-10-24: receive-window auto-tuning, receive-side scaling, receive segment coalescing). It is only called by <see cref="WindowsConfigurator"/>, after the user previewed and asked to apply, and by
/// <see cref="StartupEntry"/> for Mesura's own sign-in entry when the user ticks it; it never touches security settings.
/// Every failure is thrown for the caller to undo and report.
/// </summary>
public sealed partial class WindowsWriter : IWindowsWriter
{
    private const int DismRestartRequired = 3010;
    private readonly UserContext _user;
    private readonly SystemTools _tools;
    private readonly Func<UserContext, bool> _processIsUser;
    private readonly SystemWriteLock _writeLock;

    /// <param name="user">The signed-in user whose per-user settings are written (from the state reader).</param>
    /// <param name="tools">The tool-backed settings (boot entry, hibernation, memory agent); the same instance the state reader reads through.</param>
    /// <param name="processIsUser">
    /// Whether this process runs as <paramref name="user"/> now (0.9; <see cref="ProcessUser.Is(UserContext)"/> unless a test passes its own): checked again
    /// before a built-in app is removed or put back, beside <see cref="UserContext.ProcessIsUser"/>, because Windows does both for the account that asks.
    /// </param>
    public WindowsWriter(UserContext user, SystemTools? tools = null, Func<UserContext, bool>? processIsUser = null)
        : this(user, tools, processIsUser, SystemWriteLock.Shared)
    {
    }

    /// <param name="writeLock">The machine-wide write lock (1.0 F0, F0-03); tests pass one with a name of their own.</param>
    internal WindowsWriter(UserContext user, SystemTools? tools, Func<UserContext, bool>? processIsUser, SystemWriteLock writeLock)
    {
        _user = user ?? throw new ArgumentNullException(nameof(user));
        _tools = tools ?? new SystemTools();
        _processIsUser = processIsUser ?? ProcessUser.Is;
        _writeLock = writeLock ?? throw new ArgumentNullException(nameof(writeLock));
    }

    /// <summary>1.0 F0 (F0-03): the window and the command line share one lock (<see cref="SystemWriteLock"/>), so two Mesura changes never run on this PC at once.</summary>
    public IWriteLease BeginWrites(string purpose) => _writeLock.TryAcquire(purpose);

    public void SetSystemSetting(string kind, string name, string value) => _tools.Write(kind, name, value);

    /// <summary>
    /// Refuses an app removal or registration unless this process runs as the signed-in user (0.9): <c>Remove-AppxPackage</c> and <c>Add-AppxPackage</c> act
    /// on the account that runs them, while Mesura reads and checks the signed-in user's apps. The engine blocks such operations first; this is the last check.
    /// </summary>
    private void RequireProcessIsUser()
    {
        if (!_user.ProcessIsUser || !_processIsUser(_user))
        {
            throw new InvalidOperationException(WindowsEvaluator.OtherAccountReason(_user));
        }
    }

    public void RemoveAppx(string packageFullName)
    {
        var name = packageFullName.Split('_')[0];
        if (!FullPackageName().IsMatch(packageFullName) || AppxSetting.IsProtected(name))
        {
            throw new ArgumentException($"'{packageFullName}' isn't an app Mesura removes.", nameof(packageFullName));
        }

        RequireProcessIsUser();

        // The name was checked against a plain pattern, so it is safe inside the quotes.
        var run = Run("WindowsPowerShell\\v1.0\\powershell.exe",
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", $"Remove-AppxPackage -Package '{packageFullName}' -ErrorAction Stop"]);
        if (run.Code != 0)
        {
            throw Failed(run, $"Windows couldn't remove {name} (exit code {run.Code}); it may be a system app.");
        }
    }

    public void RestoreAppx(string packageFamilyName)
    {
        if (!FamilyPackageName().IsMatch(packageFamilyName))
        {
            throw new ArgumentException($"'{packageFamilyName}' isn't a package family name.", nameof(packageFamilyName));
        }

        RequireProcessIsUser();

        var run = Run("WindowsPowerShell\\v1.0\\powershell.exe",
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", $"Add-AppxPackage -RegisterByFamilyName -MainPackage '{packageFamilyName}' -ErrorAction Stop"]);
        if (run.Code != 0)
        {
            throw Failed(run, $"Windows has no copy of {packageFamilyName} left to register; install it again from the Microsoft Store (exit code {run.Code}).");
        }
    }

    private static readonly TimeSpan ToolTimeout = TimeSpan.FromMinutes(10);

    public void SetRegistry(string hive, string path, string name, RegistryKind kind, string value)
    {
        using var root = Root(hive);
#pragma warning disable RS0030 // The Windows configuration layer's one registry writer (class remarks).
        using var key = root.CreateSubKey(path, writable: true)
            ?? throw new InvalidOperationException($@"Couldn't open {hive}\{path} for writing.");
        if (kind == RegistryKind.DWord)
        {
            key.SetValue(name, unchecked((int)uint.Parse(value, CultureInfo.InvariantCulture)), RegistryValueKind.DWord);
        }
        else if (kind == RegistryKind.Binary)
        {
            key.SetValue(name, Convert.FromHexString(WindowsEvaluator.NormalizeHex(value).Replace(",", "", StringComparison.Ordinal)), RegistryValueKind.Binary);
        }
        else
        {
            key.SetValue(name, value, RegistryValueKind.String);
        }
#pragma warning restore RS0030
    }

    /// <summary>Writes a REG_EXPAND_SZ value; only for the signed-in user's cursor roles (the cursor bonus), nothing else needs an expandable string.</summary>
    public void SetRegistryExpandString(string hive, string path, string name, string value)
    {
        if (hive != "HKCU" || !path.StartsWith(@"Control Panel\Cursors", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($@"Expandable strings are only written under HKCU\Control Panel\Cursors, not {hive}\{path}.", nameof(path));
        }

        using var root = Root(hive);
#pragma warning disable RS0030 // The Windows configuration layer's one registry writer (class remarks).
        using var key = root.CreateSubKey(path, writable: true)
            ?? throw new InvalidOperationException($@"Couldn't open {hive}\{path} for writing.");
        key.SetValue(name, value, RegistryValueKind.ExpandString);
#pragma warning restore RS0030
    }

    public void DeleteRegistry(string hive, string path, string name)
    {
        using var root = Root(hive);
#pragma warning disable RS0030 // The Windows configuration layer's one registry writer (class remarks).
        using var key = root.OpenSubKey(path, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
#pragma warning restore RS0030
    }

    /// <summary>
    /// The token primitive's write (1.0 P5, research 04 E.2): the Windows graphics settings string is replaced (or deleted) only while it still holds what the engine read, compared right
    /// before the write through the same open key, so a change another program made in between is never overwritten. Only that one value is written this way.
    /// </summary>
    public void ReplaceRegistryString(string hive, string path, string name, string? expected, string? replacement)
    {
        if (!RegistryTokenSetting.IsLocation(hive, path, name))
        {
            throw new ArgumentException($@"Only the Windows graphics settings string is written this way, not {hive}\{path}\{name}.", nameof(name));
        }

        using var root = Root(hive);
#pragma warning disable RS0030 // The Windows configuration layer's one registry writer (class remarks).
        using var existing = root.OpenSubKey(path, writable: true);
        var found = existing?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        var same = expected is null
            ? found is null
            : found is string text && existing!.GetValueKind(name) == RegistryValueKind.String && string.Equals(text, expected, StringComparison.Ordinal);
        if (!same)
        {
            throw new InvalidOperationException($@"{hive}\{path}\{name} changed since Mesura read it, so it was left as it is.");
        }

        if (replacement is null)
        {
            existing?.DeleteValue(name, throwOnMissingValue: false);
            return;
        }

        using var key = existing is null
            ? root.CreateSubKey(path, writable: true) ?? throw new InvalidOperationException($@"Couldn't open {hive}\{path} for writing.")
            : null;
        (key ?? existing!).SetValue(name, replacement, RegistryValueKind.String);
#pragma warning restore RS0030
    }

    public void DeleteRegistryKeyIfEmpty(string hive, string path)
    {
        using var root = Root(hive);
        using (var key = root.OpenSubKey(path))
        {
            if (key is null || key.ValueCount > 0 || key.SubKeyCount > 0)
            {
                return;
            }
        }

#pragma warning disable RS0030 // The Windows configuration layer's one registry writer (class remarks).
        root.DeleteSubKey(path, throwOnMissingSubKey: false);
#pragma warning restore RS0030
    }

    public void SetServiceStart(string name, int start)
    {
        if (!PlainName().IsMatch(name))
        {
            throw new ArgumentException($"'{name}' is not a service name.", nameof(name));
        }

        using var root = Root("HKLM");
#pragma warning disable RS0030 // The Windows configuration layer's one registry writer (class remarks).
        using var key = root.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}", writable: true)
            ?? throw new InvalidOperationException($"The service {name} isn't on this system.");
        key.SetValue("Start", start, RegistryValueKind.DWord);
#pragma warning restore RS0030
    }

    public bool SetFeature(string name, bool enabled)
    {
        if (!PlainName().IsMatch(name))
        {
            throw new ArgumentException($"'{name}' is not a feature name.", nameof(name));
        }

        var run = Run("dism.exe", ["/Online", enabled ? "/Enable-Feature" : "/Disable-Feature", $"/FeatureName:{name}", "/NoRestart", "/Quiet"]);
        return run.Code switch
        {
            0 => false,
            DismRestartRequired => true,
            _ => throw new InvalidOperationException($"DISM couldn't {(enabled ? "enable" : "disable")} {name} (exit code {run.Code}).")
        };
    }

    public void CreatePowerScheme(string schemeGuid)
    {
        var guid = Guid.Parse(schemeGuid).ToString("D");
        var run = Run("powercfg.exe", ["/duplicatescheme", guid, guid]);
        if (run.Code != 0)
        {
            throw Failed(run, $"powercfg couldn't install the power scheme {guid} (exit code {run.Code}).");
        }
    }

    public void ActivatePowerScheme(string schemeGuid)
    {
        var guid = Guid.Parse(schemeGuid).ToString("D");
        var run = Run("powercfg.exe", ["/setactive", guid]);
        if (run.Code != 0)
        {
            throw Failed(run, $"powercfg couldn't make {guid} active (exit code {run.Code}).");
        }
    }

    public void DuplicatePowerScheme(string sourceGuid, string newGuid, string name, string description)
    {
        var source = Guid.Parse(sourceGuid).ToString("D");
        var destination = Guid.Parse(newGuid).ToString("D");
        if (!PlanText().IsMatch(name) || !PlanText().IsMatch(description.Length == 0 ? "-" : description))
        {
            throw new ArgumentException("A power scheme's name and description are plain text.", nameof(name));
        }

        var run = Run("powercfg.exe", ["/duplicatescheme", source, destination]);
        if (run.Code != 0)
        {
            throw Failed(run, $"powercfg couldn't copy the power scheme {source} (exit code {run.Code}).");
        }

        string[] rename = description.Length == 0 ? ["/changename", destination, name] : ["/changename", destination, name, description];
        run = Run("powercfg.exe", rename);
        if (run.Code != 0)
        {
            throw Failed(run, $"powercfg couldn't name the power scheme {destination} (exit code {run.Code}).");
        }
    }

    /// <summary>
    /// Sets an advanced property with Windows' own cmdlet, on the adapter named by its interface GUID (never by position or a class-key index): the
    /// cmdlet validates the value against the driver's own list and restarts the adapter; the script then waits (up to 40 seconds) for the adapter to be
    /// up again. The GUID, keyword and value are checked against plain patterns first, so nothing of a catalog edit is part of the command line.
    /// </summary>
    public void SetAdapterProperty(string interfaceGuid, string keyword, string registryValue)
    {
        if (!AdapterGuid().IsMatch(interfaceGuid) || !AdapterKeyword().IsMatch(keyword) || !AdapterRegistryValue().IsMatch(registryValue))
        {
            throw new ArgumentException("An adapter property, its value and the adapter are plain words and a GUID.", nameof(keyword));
        }

        RunAdapterCommand($"Set-NetAdapterAdvancedProperty -RegistryKeyword '{keyword}' -RegistryValue '{registryValue}' -ErrorAction Stop", interfaceGuid, waitForLink: true);
    }

    public void SetAdapterBinding(string interfaceGuid, string componentId, bool enabled)
    {
        if (!AdapterGuid().IsMatch(interfaceGuid) || !AdapterComponent().IsMatch(componentId))
        {
            throw new ArgumentException("An adapter binding is a Microsoft component id.", nameof(componentId));
        }

        RunAdapterCommand($"{(enabled ? "Enable" : "Disable")}-NetAdapterBinding -ComponentID '{componentId}' -ErrorAction Stop", interfaceGuid, waitForLink: false);
    }

    public void SetAdapterPower(string interfaceGuid, bool allowTurnOff)
    {
        if (!AdapterGuid().IsMatch(interfaceGuid))
        {
            throw new ArgumentException("An adapter is named by its GUID.", nameof(interfaceGuid));
        }

        RunAdapterCommand($"Set-NetAdapterPowerManagement -AllowComputerToTurnOffDevice {(allowTurnOff ? "Enabled" : "Disabled")} -ErrorAction Stop", interfaceGuid, waitForLink: false);
    }

    private static void RunAdapterCommand(string cmdlet, string interfaceGuid, bool waitForLink)
    {
        var run = Run("WindowsPowerShell\\v1.0\\powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", AdapterScript(cmdlet, interfaceGuid, waitForLink)], utf8: true);
        if (AdapterFailure(run.Code, run.Text) is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>
    /// The PowerShell the adapter writes run (internal for tests). Product quality, Phase 1 (MQ-07): a terminating error is caught and written as one line Mesura
    /// can read: the error's category and fully qualified id (never translated, so they classify the failure on any display language), its HRESULT and its
    /// message (in the display language, for the technical details only). Exit 3: the adapter didn't come back up; exit 4: the adapter isn't listed.
    /// </summary>
    internal static string AdapterScript(string cmdlet, string interfaceGuid, bool waitForLink)
    {
        var wait = waitForLink
            ? "; $end = (Get-Date).AddSeconds(40); do { Start-Sleep -Milliseconds 500; $up = (Get-NetAdapter | Where-Object { $_.InterfaceGuid -eq $guid }).Status -eq 'Up' } until ($up -or (Get-Date) -gt $end); if (-not $up) { exit 3 }"
            : "";
        var body = $"$guid = '{interfaceGuid}'; $adapter = Get-NetAdapter | Where-Object {{ $_.InterfaceGuid -eq $guid }}; if (-not $adapter) {{ exit 4 }}; $wasUp = $adapter.Status -eq 'Up'; "
            + $"$adapter | {cmdlet}{(waitForLink ? wait.Replace("if (-not $up)", "if ($wasUp -and -not $up)", StringComparison.Ordinal) : "")}";
        return Guarded(body);
    }

    /// <summary>PowerShell that runs <paramref name="body"/> stopping at the first error, which it writes as the one error line <see cref="ToolErrors.Parse"/> reads (internal for tests).</summary>
    internal static string Guarded(string body) =>
        "$ErrorActionPreference = 'Stop'; [Console]::OutputEncoding = [System.Text.Encoding]::UTF8; try { " + body + " } catch { $e = $_; "
        + "[Console]::Error.WriteLine('" + ToolErrors.Marker + "|' + $e.CategoryInfo.Category + '|' + $e.FullyQualifiedErrorId + '|' + ('{0:X8}' -f $e.Exception.HResult) + '|' + ($e.Exception.Message -replace '[\\r\\n|]+', ' ')); exit 1 }";

    /// <summary>What an adapter script's exit code and error output mean (internal for tests): <c>null</c> when it succeeded, otherwise the failure with its cause.</summary>
    internal static WindowsWriteException? AdapterFailure(int exitCode, string text) => exitCode switch
    {
        0 => null,
        3 => new WindowsWriteException("The adapter didn't come back up within 40 seconds of the change.", WindowsFailure.AdapterNotBack, NonEmpty(text)),
        4 => new WindowsWriteException("Windows no longer lists this adapter, so nothing was changed.", WindowsFailure.ToolFailed, NonEmpty(text)),
        _ => ToolErrors.Parse(text) is { } error
            ? new WindowsWriteException(
                $"Windows refused the change (exit code {exitCode}): {ToolErrors.Explain(ToolErrors.Classify(error.Category, error.ErrorId))} [{error.Category}; {error.ErrorId}; 0x{error.HResult}]",
                ToolErrors.Classify(error.Category, error.ErrorId), NonEmpty(error.Message))
            : new WindowsWriteException($"Windows refused the change (exit code {exitCode}): {ToolErrors.Explain(WindowsFailure.ToolFailed)}", WindowsFailure.ToolFailed, NonEmpty(text)),
    };

    private static string? NonEmpty(string text) => text.Length > 0 ? text : null;

    /// <summary>A tool's exit code and the start of what it wrote (its error output, else its output), bounded, for the technical details.</summary>
    private readonly record struct ToolRun(int Code, string Text);

    private static WindowsWriteException Failed(ToolRun run, string message) => new(message, WindowsFailure.ToolFailed, run.Text.Length > 0 ? run.Text : null);

    public void SetSchemeValue(string scheme, string subgroup, string setting, uint value, bool dc)
    {
        var s = Guid.Parse(scheme).ToString("D");
        var g = Guid.Parse(subgroup).ToString("D");
        var p = Guid.Parse(setting).ToString("D");
        var run = Run("powercfg.exe", [dc ? "/setdcvalueindex" : "/setacvalueindex", s, g, p, value.ToString(CultureInfo.InvariantCulture)]);
        if (run.Code != 0)
        {
            throw Failed(run, $"powercfg couldn't set {p} in the power scheme {s} (exit code {run.Code}).");
        }
    }

    public void SetPowerSetting(string scheme, string subgroup, string setting, uint acValue)
    {
        var s = Guid.Parse(scheme).ToString("D");
        var g = Guid.Parse(subgroup).ToString("D");
        var p = Guid.Parse(setting).ToString("D");
        var run = Run("powercfg.exe", ["/setacvalueindex", s, g, p, acValue.ToString(CultureInfo.InvariantCulture)]);
        if (run.Code != 0)
        {
            throw Failed(run, $"powercfg couldn't set {p} (exit code {run.Code}).");
        }

        // Re-apply whichever plan is active so the new value takes effect, without switching plans.
        run = Run("powercfg.exe", ["/setactive", "SCHEME_CURRENT"]);
        if (run.Code != 0)
        {
            throw Failed(run, $"powercfg couldn't re-apply the active plan (exit code {run.Code}).");
        }
    }

    public void SetTaskEnabled(string path, bool enabled)
    {
        if (!TaskPath().IsMatch(path))
        {
            throw new ArgumentException($"'{path}' is not one of Windows' own scheduled tasks.", nameof(path));
        }

        var run = Run("schtasks.exe", ["/Change", "/TN", path, enabled ? "/ENABLE" : "/DISABLE"]);
        if (run.Code != 0)
        {
            throw new InvalidOperationException($"schtasks couldn't turn {path} {(enabled ? "on" : "off")} (exit code {run.Code}).");
        }
    }

    public void SetTcpGlobal(string name, string value)
    {
        if (!TcpGlobalSetting.IsAllowed(name, value))
        {
            throw new ArgumentException($"'{name}={value}' isn't a TCP setting Mesura writes.", nameof(name));
        }

        string[] arguments = name.Equals("heuristics", StringComparison.OrdinalIgnoreCase)
            ? ["interface", "tcp", "set", "heuristics", value.ToLowerInvariant()]
            : ["interface", "tcp", "set", "global", $"{name.ToLowerInvariant()}={value.ToLowerInvariant()}"];
        var run = Run("netsh.exe", arguments);
        if (run.Code != 0)
        {
            throw Failed(run, $"netsh couldn't set the TCP setting {name} to {value} (exit code {run.Code}).");
        }
    }

    public void DeletePowerScheme(string schemeGuid)
    {
        var guid = Guid.Parse(schemeGuid).ToString("D");
        var run = Run("powercfg.exe", ["/delete", guid]);
        if (run.Code != 0)
        {
            throw Failed(run, $"powercfg couldn't delete the power scheme {guid} (exit code {run.Code}).");
        }
    }

    /// <summary>
    /// The root a catalog hive maps to: HKLM itself, or for HKCU the signed-in user's own hive under HKEY_USERS (never
    /// the hive of whatever account this process runs as). Without a resolved user, per-user writes are refused.
    /// </summary>
    private RegistryKey Root(string hive)
    {
        if (hive == "HKLM")
        {
            return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        }

        if (hive != "HKCU")
        {
            throw new ArgumentException($"Unsupported hive '{hive}'.", nameof(hive));
        }

        if (!_user.Resolved)
        {
            throw new InvalidOperationException($"Per-user settings refused: {_user.Reason}");
        }

        using var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
#pragma warning disable RS0030 // The Windows configuration layer's one registry writer (class remarks).
        return users.OpenSubKey(_user.Sid!, writable: true)
            ?? throw new InvalidOperationException($"The registry of {_user.Account} isn't loaded.");
#pragma warning restore RS0030
    }

    /// <summary>
    /// Runs a System32 tool with fixed arguments and returns its exit code with the start of its error output (else its output), so a failure can say what the
    /// tool said (product quality, Phase 1, MQ-07; before, the text was drained and dropped). <paramref name="utf8"/>: the tool writes UTF-8 (the adapter script sets it).
    /// </summary>
    private static ToolRun Run(string tool, IReadOnlyList<string> arguments, bool utf8 = false)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, tool))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (utf8)
        {
            info.StandardOutputEncoding = System.Text.Encoding.UTF8;
            info.StandardErrorEncoding = System.Text.Encoding.UTF8;
        }
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = info };
        try
        {
#pragma warning disable RS0030 // The Windows configuration layer's fixed dism/powercfg launches (class remarks).
            if (!process.Start())
#pragma warning restore RS0030
            {
                throw new InvalidOperationException($"{tool} could not be started.");
            }
        }
        catch (Win32Exception e)
        {
            throw new InvalidOperationException($"{tool} could not be started: {e.Message}", e);
        }

        // Both pipes are drained so a chatty tool can't block on a full buffer; what they hold is kept for a failure's technical details.
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(ToolTimeout))
        {
#pragma warning disable RS0030 // Stopping the tool this class started, after its timeout (class remarks).
            process.Kill(entireProcessTree: true);
#pragma warning restore RS0030
            throw new WindowsWriteException($"{tool} did not finish within {ToolTimeout.TotalMinutes:0} minutes and was stopped.", WindowsFailure.TimedOut);
        }

        process.WaitForExit(); // lets the redirected pipes finish
        var text = errors.Wait(TimeSpan.FromSeconds(5)) && errors.Result.Trim().Length > 0 ? errors.Result
            : output.Wait(TimeSpan.FromSeconds(5)) ? output.Result : "";
        return new ToolRun(process.ExitCode, ToolErrors.Bounded(text));
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,128}$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainName();

    [GeneratedRegex(@"^\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$", RegexOptions.CultureInvariant)]
    private static partial Regex AdapterGuid();

    [GeneratedRegex(@"^\*?[A-Za-z0-9_]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex AdapterKeyword();

    [GeneratedRegex(@"^[0-9]{1,10}$", RegexOptions.CultureInvariant)]
    private static partial Regex AdapterRegistryValue();

    [GeneratedRegex(@"^ms_[a-z0-9]{2,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex AdapterComponent();

    // The catalog's rule for a Mesura power plan's name and description (letters, digits, spaces and . , - ( )).
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 .,()-]{0,120}$", RegexOptions.CultureInvariant)]
    private static partial Regex PlanText();

    // Name_Version_Architecture_ResourceId_PublisherId, as Windows names an installed package.
    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{2,99}_[0-9.]{1,40}_[A-Za-z0-9]{1,10}_[A-Za-z0-9-]{0,40}_[a-z0-9]{13}$", RegexOptions.CultureInvariant)]
    private static partial Regex FullPackageName();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{2,99}_[a-z0-9]{13}$", RegexOptions.CultureInvariant)]
    private static partial Regex FamilyPackageName();

    // The same rule the catalog enforces: only Windows' own tasks, plain names.
    [GeneratedRegex(@"^\\Microsoft\\Windows(\\[A-Za-z0-9 ._()-]+)+$", RegexOptions.CultureInvariant)]
    private static partial Regex TaskPath();
}
