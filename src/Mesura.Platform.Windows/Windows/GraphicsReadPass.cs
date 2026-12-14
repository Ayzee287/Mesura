using Mesura.Core.GpuControl;
using Mesura.Core.Windows;
using Mesura.Platform.Windows.Gpu;

namespace Mesura.Platform.Windows.Windows;

/// <summary>
/// 1.0 F0 (F0-02): what the window's own command line can hand over whole, so a pass reads each driver once: AMD's report (<c>gpu amd --json</c>), NVIDIA's (<c>gpu nvidia --json</c>) and the
/// drivers' variable-refresh report (<c>gpu vrr --json</c>). Implemented by the setup layer, the one owner of that process launch. <c>null</c> means it couldn't be read; never a guess.
/// </summary>
internal interface IGpuReportSource
{
    AmdAdlxReport? ReadAmdReport();

    NvidiaReport? ReadNvidiaReport();

    VrrAssessment? ReadVrrReport(out IReadOnlyList<string> notes);
}

/// <summary>
/// Where one <see cref="GraphicsReadPass"/> reads from. The command line reads the drivers directly; the window asks its command line (<see cref="IGpuReportSource"/>). Tests pass their own,
/// counting each call.
/// </summary>
/// <param name="PerFeature">For a tool source that can only answer one setting at a time (a test's stand-in): asked for each setting, as before 1.0 F0.</param>
internal sealed record GraphicsReadSources(
    Func<GpuRoleAssessment> Roles,
    Func<bool?> AmdAdapterPresent,
    Func<AmdAdlxReport?> Amd,
    Func<NvidiaReport?> Nvidia,
    Func<(VrrAssessment? Vrr, string? Problem)> Vrr,
    Func<(IReadOnlyList<GraphicsDisplay>? Displays, string? Problem)> Displays,
    string AmdUnreadable,
    string NvidiaUnreadable,
    Func<string, string, GpuFeatureReading?>? PerFeature = null)
{
    /// <summary>The sources of this process: the drivers directly in the command line; the command line, through <paramref name="tools"/>, in the window.</summary>
    public static GraphicsReadSources For(ISystemSettingSource? tools)
    {
        Func<(IReadOnlyList<GraphicsDisplay>?, string?)> displays = () => (GpuRoleReader.ReadDisplays(out var problem), problem);
        if (AmdCommandLine.IsCommandLine)
        {
            return new(GpuRoleReader.Read, GpuFeatureReader.AmdAdapterPresent, AmdGpuReader.Read, NvidiaGpuReader.Read,
                () =>
                {
                    var facts = VrrFactsReader.Read(out var notes);
                    return (DisplayVrr.Assess(facts), notes.Count > 0 ? string.Join(" ", notes) : null);
                },
                displays, "ADLX could not be read.", "NVAPI could not be read.");
        }

        var reports = tools as IGpuReportSource;
        return new(GpuRoleReader.Read, GpuFeatureReader.AmdAdapterPresent,
            () => reports?.ReadAmdReport(),
            () => reports?.ReadNvidiaReport(),
            () =>
            {
                var vrr = reports is not null ? reports.ReadVrrReport(out _) : tools?.ReadVrr();
                return (vrr, vrr is null ? "The graphics drivers' variable-refresh report could not be read." : null);
            },
            displays,
            tools is null ? "The window has no way to ask the command line that reads the AMD driver." : "The command line that reads the AMD driver could not be run, or printed no report.",
            tools is null ? "The window has no way to ask the command line that reads the NVIDIA driver." : "The command line that reads the NVIDIA driver could not be run, or printed no report.",
            reports is null && tools is not null ? tools.ReadGpuFeature : null);
    }
}

/// <summary>
/// 1.0 F0 (F0-02): one evaluation pass's graphics readings, read once each, when first asked, and then kept unchanged for the pass: which GPU games run on, each GPU driver's report, the
/// displays and their variable refresh. Every setting of a maker is judged from that maker's one report and the one role reading, so two settings of a pass never come from different
/// moments, GPUs or driver sessions, and a setting that can't be read keeps its own reason. It is created for a pass and dropped with it: there is nothing to invalidate. A write never
/// reads from a pass (<see cref="SystemStateReader.ForEvaluationPass"/>).
/// </summary>
internal sealed class GraphicsReadPass
{
    private readonly GraphicsReadSources _sources;
    private readonly Lazy<GpuRoleAssessment> _roles;
    private readonly Lazy<bool?> _amdPresent;
    private readonly Lazy<AmdAdlxReport?> _amd;
    private readonly Lazy<NvidiaReport?> _nvidia;
    private readonly Lazy<DisplaySyncFacts> _displaySync;
    private readonly Dictionary<(string, string), GpuFeatureReading?> _perFeature = [];
    private readonly Lock _gate = new();

    public GraphicsReadPass(GraphicsReadSources sources)
    {
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        _roles = new(sources.Roles, LazyThreadSafetyMode.ExecutionAndPublication);
        _amdPresent = new(sources.AmdAdapterPresent, LazyThreadSafetyMode.ExecutionAndPublication);
        _amd = new(sources.Amd, LazyThreadSafetyMode.ExecutionAndPublication);
        _nvidia = new(sources.Nvidia, LazyThreadSafetyMode.ExecutionAndPublication);
        _displaySync = new(() =>
        {
            var (displays, displaysProblem) = sources.Displays();
            var (vrr, vrrProblem) = sources.Vrr();
            return new DisplaySyncFacts(_roles.Value, displays, displaysProblem, vrr, vrrProblem);
        }, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The facts the variable-refresh set's conditions are judged on, read once for the pass.</summary>
    public DisplaySyncFacts DisplaySync => _displaySync.Value;

    /// <summary>What the driver says about one setting, judged for the GPU games run on, from this pass's reports; <c>null</c> for a setting Mesura doesn't read.</summary>
    public GpuFeatureReading? ReadGpuFeature(string vendor, string feature)
    {
        if (!GpuSetting.Allowed.Any(a => a.Vendor.Equals(vendor, StringComparison.OrdinalIgnoreCase) && a.Feature.Equals(feature, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        if (vendor.Equals(GpuSetting.Nvidia, StringComparison.OrdinalIgnoreCase))
        {
            if (_sources.PerFeature is { } ask)
            {
                return PerFeature(ask, vendor, feature);
            }

            // 1.0 F0 (F0-01): Windows lists adapters and none is NVIDIA's: there is no NVIDIA adapter, said as such, and NVIDIA's report isn't asked for. Before, the window asked its
            // command line anyway, and when that printed no report the setting read "unreadable" while the command line itself said "no NVIDIA adapter" for the same PC.
            if (_roles.Value is { Adapters.Count: > 0 } roles && !roles.Adapters.Any(a => a.Adapter.VendorId == GpuRoles.NvidiaVendorId))
            {
                return GpuFeatureReading.None(GpuAvailability.NoAdapter);
            }

            return _nvidia.Value is { } nvidia
                ? GpuFeatureReader.FromNvidia(nvidia, _roles.Value, feature)
                : GpuFeatureReading.None(GpuAvailability.Unreadable, _sources.NvidiaUnreadable);
        }

        // ADLX is asked only when Windows lists an AMD display adapter, so an NVIDIA or Intel PC never loads AMD's library.
        switch (_amdPresent.Value)
        {
            case null:
                return GpuFeatureReading.None(GpuAvailability.Unreadable, "Windows' list of graphics adapters couldn't be read.");
            case false:
                return GpuFeatureReading.None(GpuAvailability.NoAdapter);
        }

        if (_sources.PerFeature is { } askAmd)
        {
            return PerFeature(askAmd, vendor, feature);
        }

        if (_amd.Value is not { } amd)
        {
            return GpuFeatureReading.None(GpuAvailability.Unreadable, _sources.AmdUnreadable);
        }

        return feature.Equals(GpuSetting.AntiLag, StringComparison.OrdinalIgnoreCase)
            ? GpuFeatureReader.FromReport(amd, _roles.Value)
            : GpuFeatureReader.FromReport(amd, _roles.Value, feature);
    }

    private GpuFeatureReading? PerFeature(Func<string, string, GpuFeatureReading?> ask, string vendor, string feature)
    {
        var key = (vendor.ToLowerInvariant(), feature.ToLowerInvariant());
        lock (_gate)
        {
            if (!_perFeature.TryGetValue(key, out var reading))
            {
                reading = ask(vendor, feature)
                    ?? GpuFeatureReading.None(GpuAvailability.Unreadable, vendor.Equals(GpuSetting.Nvidia, StringComparison.OrdinalIgnoreCase) ? _sources.NvidiaUnreadable : _sources.AmdUnreadable);
                _perFeature[key] = reading;
            }

            return reading;
        }
    }
}

/// <summary>
/// 1.0 F0 (F0-02): the reader of one evaluation pass: every reading as <see cref="SystemStateReader"/> makes it, except the graphics readings, which come from the pass's one snapshot. Only
/// for evaluating; the engine refuses it for writing (<see cref="IEvaluationPass"/>).
/// </summary>
internal sealed class EvaluationPassReader(ISystemReader inner, GraphicsReadPass pass) : ISystemReader, IEvaluationPass
{
    public int Build => inner.Build;

    public bool IsElevated => inner.IsElevated;

    public UserContext User => inner.User;

    public bool? HasBattery => inner.HasBattery;

    public bool? ModernStandby => inner.ModernStandby;

    public bool? PolicyEdition => inner.PolicyEdition;

    public ulong? PhysicalMemoryBytes => inner.PhysicalMemoryBytes;

    public bool? HybridCpu => inner.HybridCpu;

    public RegistryReading ReadRegistry(string hive, string path, string name) => inner.ReadRegistry(hive, path, name);

    public ServiceReading ReadService(string name) => inner.ReadService(name);

    public FeatureState ReadFeature(string name) => inner.ReadFeature(name);

    public FeatureState ReadTask(string path) => inner.ReadTask(path);

    public PowerReading ReadPower() => inner.ReadPower();

    public uint? ReadPowerSetting(string scheme, string subgroup, string setting) => inner.ReadPowerSetting(scheme, subgroup, setting);

    public uint? ReadPowerSettingDc(string scheme, string subgroup, string setting) => inner.ReadPowerSettingDc(scheme, subgroup, setting);

    public string? ReadTcpGlobal(string name) => inner.ReadTcpGlobal(name);

    public IReadOnlyList<AdapterReading>? ReadAdapters() => inner.ReadAdapters();

    public GpuFeatureReading? ReadGpuFeature(string vendor, string feature) => pass.ReadGpuFeature(vendor, feature);

    public DisplaySyncFacts? ReadDisplaySync() => pass.DisplaySync;

    public string? ReadEffect(string kind) => inner.ReadEffect(kind);

    public IReadOnlyList<string> EnumerateSubKeys(string hive, string path) => inner.EnumerateSubKeys(hive, path);

    public string? ReadSystemSetting(string kind, string name) => inner.ReadSystemSetting(kind, name);

    public IReadOnlyList<string>? ReadAppxPackages(string name) => inner.ReadAppxPackages(name);

    /// <summary>Already a pass: a nested evaluation shares its snapshot.</summary>
    public ISystemReader ForEvaluationPass() => this;
}
