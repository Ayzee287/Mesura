using System.ComponentModel;
using System.Diagnostics;
using Mesura.Core.Windows;
using Microsoft.Win32;

namespace Mesura.Setup.Windows.Windows;

/// <summary>
/// Reads and changes the <see cref="SystemSetting"/> kinds that need a Windows tool, as the second owner (beside
/// <see cref="WindowsWriter"/>) of fixed System32 launches: <c>bcdedit.exe</c> for the current boot entry's elements,
/// <c>powercfg.exe /hibernate</c> for hibernation, and <c>powershell.exe</c> running only the memory agent's own cmdlets
/// (<c>Get-MMAgent</c>, <c>Enable-MMAgent</c>, <c>Disable-MMAgent</c>). The arguments come from fixed words: the kind, name and
/// value are checked against <see cref="SystemSetting.Allowed"/> first, so nothing from a catalog edit is ever part of a
/// command line. A failed or refused read is <c>null</c> (unknown), never a guess.
/// </summary>
public sealed class SystemTools : ISystemSettingSource, Mesura.Platform.Windows.Windows.IGpuReportSource
{
    // 1.0 F0 (F0-02): each driver's whole report, so an evaluation pass starts the command line once per report instead of once per setting.
    Mesura.Platform.Windows.Gpu.AmdAdlxReport? Mesura.Platform.Windows.Windows.IGpuReportSource.ReadAmdReport() => Mesura.Setup.Windows.Gpu.GpuCommandLineRunner.ReadAmd();

    Mesura.Platform.Windows.Gpu.NvidiaReport? Mesura.Platform.Windows.Windows.IGpuReportSource.ReadNvidiaReport() => Mesura.Setup.Windows.Gpu.GpuCommandLineRunner.ReadNvidia();

    Mesura.Core.GpuControl.VrrAssessment? Mesura.Platform.Windows.Windows.IGpuReportSource.ReadVrrReport(out IReadOnlyList<string> notes) =>
        Mesura.Setup.Windows.Gpu.GpuCommandLineRunner.ReadVrr(out notes);

    /// <summary>
    /// What the GPU driver says about one setting (0.6: AMD Anti-Lag; 1.0 P6: the NVIDIA and AMD settings of <see cref="GpuSetting.Allowed"/>), asked of Mesura's own command line
    /// (<see cref="Mesura.Setup.Windows.Gpu.GpuCommandLineRunner"/>) so a crash inside the driver's library never ends the window.
    /// </summary>
    public GpuFeatureReading? ReadGpuFeature(string vendor, string feature) => Mesura.Setup.Windows.Gpu.GpuCommandLineRunner.ReadFeature(vendor, feature);

    /// <summary>1.0 P6: what the graphics drivers say about variable refresh, through the command line (for the variable-refresh set's conditions).</summary>
    public Mesura.Core.GpuControl.VrrAssessment? ReadVrr() => Mesura.Setup.Windows.Gpu.GpuCommandLineRunner.ReadVrr(out _);

    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(60);

    private static readonly Dictionary<string, string> MemoryAgentParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        ["memorycompression"] = "MemoryCompression",
        ["pagecombining"] = "PageCombining",
        ["applicationlaunchprefetching"] = "ApplicationLaunchPrefetching",
        ["applicationprelaunch"] = "ApplicationPreLaunch",
    };

    private readonly object _gate = new();
    private Dictionary<string, string>? _bcd;
    private bool _bcdRead;
    private Dictionary<string, string>? _memoryAgent;
    private bool _memoryAgentRead;

    public string? Read(string kind, string name)
    {
        if (!SystemSetting.Allowed.ContainsKey($"{kind}:{name}"))
        {
            return null;
        }

        return kind.ToLowerInvariant() switch
        {
            "bcd" => ReadBcd(name),
            "hibernate" => ReadHibernate(),
            "mmagent" => ReadMemoryAgent(name),
            _ => null,
        };
    }

    /// <summary>
    /// <c>fsutil behavior query disablelastaccess</c> (read only; it answers without administrator rights): the number after the equals
    /// sign is Windows' own code (bit 0 set: updates disabled; 2 and 3: system managed), whatever the display language.
    /// </summary>
    public string? ReadEffect(string kind)
    {
        if (!string.Equals(kind, "ntfsLastAccess", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var (code, output) = Run("fsutil.exe", ["behavior", "query", "disablelastaccess"]);
        if (code != 0)
        {
            return null;
        }

        var equals = output.IndexOf('=', StringComparison.Ordinal);
        if (equals < 0)
        {
            return null;
        }

        var digits = new string(output[(equals + 1)..].SkipWhile(char.IsWhiteSpace).TakeWhile(char.IsAsciiDigit).ToArray());
        return uint.TryParse(digits, out var value) && value <= 3 ? ((value & 1) == 1 ? "disabled" : "enabled") : null;
    }

    public void Refresh()
    {
        lock (_gate)
        {
            _bcd = null;
            _bcdRead = false;
            _memoryAgent = null;
            _memoryAgentRead = false;
        }
    }

    /// <summary>Changes one setting. The kind, name and value must be among <see cref="SystemSetting.Allowed"/>.</summary>
    public void Write(string kind, string name, string value)
    {
        if (!SystemSetting.IsAllowed(kind, name, value))
        {
            throw new ArgumentException($"'{kind}:{name}={value}' isn't a setting Mesura writes.", nameof(name));
        }

        var key = name.ToLowerInvariant();
        var word = value.ToLowerInvariant();
        switch (kind.ToLowerInvariant())
        {
            case "bcd":
            {
                string[] arguments = word == "absent" ? ["/deletevalue", "{current}", key] : ["/set", "{current}", key, word];
                var (code, _) = Run("bcdedit.exe", arguments);
                if (code != 0 && word != "absent")
                {
                    throw new InvalidOperationException($"bcdedit couldn't set {key} to {word} (exit code {code}).");
                }

                // Deleting an element that isn't there fails harmlessly: the goal (absent) holds.
                break;
            }

            case "hibernate":
            {
                var (code, _) = Run("powercfg.exe", ["/hibernate", word]);
                if (code != 0)
                {
                    throw new InvalidOperationException($"powercfg couldn't turn hibernation {word} (exit code {code}).");
                }

                break;
            }

            case "mmagent":
            {
                var parameter = MemoryAgentParameters[key];
                var cmdlet = word == "enabled" ? "Enable-MMAgent" : "Disable-MMAgent";
                var (code, _) = Run("WindowsPowerShell\\v1.0\\powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", $"{cmdlet} -{parameter}"]);
                if (code != 0)
                {
                    throw new InvalidOperationException($"{cmdlet} -{parameter} failed (exit code {code}).");
                }

                break;
            }

            default:
                throw new ArgumentException($"Unknown system setting kind '{kind}'.", nameof(kind));
        }

        Refresh();
    }

    private string? ReadBcd(string name)
    {
        Dictionary<string, string>? elements;
        lock (_gate)
        {
            if (!_bcdRead)
            {
                _bcd = ParseBcd();
                _bcdRead = true;
            }

            elements = _bcd;
        }

        if (elements is null)
        {
            return null; // bcdedit needs administrator rights to read the store
        }

        return BcdValue(name, elements.TryGetValue(name.ToLowerInvariant(), out var raw) ? raw : null);
    }

    /// <summary>
    /// One element's value as Mesura knows it: <c>absent</c> when bcdedit doesn't list it, the value in lower case when it is one Mesura can read and give back
    /// (<see cref="SystemSetting.Allowed"/>), and otherwise <c>null</c>, unknown (product quality S-03). bcdedit prints booleans in the display language
    /// (a Russian Windows is expected to print a word other than "Yes"/"No"); such a word is never translated or guessed, so the operation reads "couldn't check" and
    /// Apply refuses it as unreadable instead of failing on a value it can't restore. A language-independent reading (WMI <c>BcdStore</c>) is option O-05.
    /// </summary>
    internal static string? BcdValue(string name, string? raw) =>
        raw is null ? "absent" : SystemSetting.IsAllowed("bcd", name, raw.Trim()) ? raw.Trim().ToLowerInvariant() : null;

    private static Dictionary<string, string>? ParseBcd()
    {
        var (code, output) = Run("bcdedit.exe", ["/enum", "{current}"]);
        return BcdElements(code, output);
    }

    /// <summary>
    /// The elements of a listing Mesura recognises, or <c>null</c> (unknown) for any other answer: bcdedit failed or could not start, printed nothing, or printed
    /// something without the identifier line every <c>bcdedit /enum {current}</c> listing starts with (a message or another layout). Only a recognised listing
    /// may read an element it lacks as "absent" (Windows' default): from any other answer that would claim a value nobody read (Validation Gate 1, S-03).
    /// The identifier line is found by its value, <c>{current}</c>, not by its label: bcdedit prints that label in the display language ("идентификатор" on
    /// Russian Windows: message 0x01001024 of ru-RU <c>bcdedit.exe.mui</c>), while the element names and Yes/No are not in its language resources at all
    /// (they are text inside <c>bcdedit.exe</c>; read on Windows 11 26200, not observed on a Russian desktop).
    /// </summary>
    internal static Dictionary<string, string>? BcdElements(int exitCode, string output)
    {
        if (exitCode != 0)
        {
            return null;
        }

        var elements = ParseBcdOutput(output);
        return elements.Values.Any(v => v.Equals("{current}", StringComparison.OrdinalIgnoreCase)) ? elements : null;
    }

    /// <summary><c>bcdedit /enum {current}</c>'s lines "name   value" (two or more spaces between); headings, rules and continuation lines are skipped.</summary>
    internal static Dictionary<string, string> ParseBcdOutput(string output)
    {
        var elements = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split('\n'))
        {
            var text = line.TrimEnd('\r');
            var gap = text.IndexOf("  ", StringComparison.Ordinal);
            if (gap <= 0 || text.StartsWith('-') || text.StartsWith(' '))
            {
                continue;
            }

            elements[text[..gap].Trim().ToLowerInvariant()] = text[gap..].Trim();
        }

        return elements;
    }

    private static string? ReadHibernate()
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power");
            return key?.GetValue("HibernateEnabled") is int value ? (value != 0 ? "on" : "off") : null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private string? ReadMemoryAgent(string name)
    {
        Dictionary<string, string>? flags;
        lock (_gate)
        {
            if (!_memoryAgentRead)
            {
                _memoryAgent = ParseMemoryAgent();
                _memoryAgentRead = true;
            }

            flags = _memoryAgent;
        }

        return flags is not null && flags.TryGetValue(name.ToLowerInvariant(), out var state) ? state : null;
    }

    private static Dictionary<string, string>? ParseMemoryAgent()
    {
        const string script = "$a = Get-MMAgent -ErrorAction Stop; 'memorycompression=' + $a.MemoryCompression; 'pagecombining=' + $a.PageCombining; "
            + "'applicationlaunchprefetching=' + $a.ApplicationLaunchPrefetching; 'applicationprelaunch=' + $a.ApplicationPreLaunch";
        var (code, output) = Run("WindowsPowerShell\\v1.0\\powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script]);
        if (code != 0)
        {
            return null; // the memory agent needs administrator rights to read
        }

        var flags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split('\n'))
        {
            var parts = line.Trim().Split('=', 2);
            if (parts.Length == 2 && parts[1].Trim().ToLowerInvariant() is "true" or "false")
            {
                flags[parts[0]] = parts[1].Trim().Equals("true", StringComparison.OrdinalIgnoreCase) ? "enabled" : "disabled";
            }
        }

        return flags.Count == 0 ? null : flags;
    }

    /// <summary>Runs a System32 tool with fixed arguments; returns its exit code and standard output.</summary>
    private static (int Code, string Output) Run(string tool, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, tool))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = info };
        try
        {
#pragma warning disable RS0030 // The setup layer's fixed bcdedit/powercfg/PowerShell launches (class remarks).
            if (!process.Start())
#pragma warning restore RS0030
            {
                return (-1, "");
            }
        }
        catch (Win32Exception)
        {
            return (-1, "");
        }

        var output = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(ToolTimeout))
        {
#pragma warning disable RS0030 // Stopping the tool this class started, after its timeout (class remarks).
            process.Kill(entireProcessTree: true);
#pragma warning restore RS0030
            return (-1, "");
        }

        process.WaitForExit(); // let the redirected output finish
        return (process.ExitCode, output.GetAwaiter().GetResult());
    }
}
