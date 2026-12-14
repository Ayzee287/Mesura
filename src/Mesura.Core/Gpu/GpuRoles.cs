using System.Globalization;

namespace Mesura.Core.GpuControl;

/// <summary>What one graphics adapter is for on this PC (1.0 P1, research 05-F.2).</summary>
public enum GpuRole
{
    /// <summary>The adapter Windows hands to a game that asks for high performance: the one games run on.</summary>
    Gaming,

    /// <summary>Not the gaming adapter, but it drives at least one active display.</summary>
    DisplayOnly,

    /// <summary>Not the gaming adapter and it drives no active display.</summary>
    Idle,

    /// <summary>Which adapter games run on could not be established, so no adapter is said to be the gaming one.</summary>
    Unknown,
}

/// <summary>Why the gaming adapter is the one named, or why none could be named.</summary>
public enum GpuRoleBasis
{
    /// <summary>The PC has exactly one hardware graphics adapter.</summary>
    SingleHardwareAdapter,

    /// <summary>The first hardware adapter in Windows' own high-performance order, and nothing contradicts it.</summary>
    WindowsHighPerformanceOrder,

    /// <summary>Windows' list of graphics adapters could not be read.</summary>
    AdaptersUnreadable,

    /// <summary>Windows lists no hardware graphics adapter (only a software one, such as the Basic Render Driver).</summary>
    NoHardwareAdapter,

    /// <summary>Whether an adapter is hardware or integrated could not be read on a PC with more than one.</summary>
    KindUnreadable,

    /// <summary>Several hardware adapters, and Windows' high-performance order could not be read.</summary>
    OrderUnreadable,

    /// <summary>Windows ranks an integrated adapter first while a discrete one is present: the signals disagree, so no guess is made.</summary>
    OrderContradicts,
}

/// <summary>
/// One graphics adapter as Windows lists it (DXCore), the input to the role rule. Every value Windows did not give is <c>null</c>, never a default; the rule never looks at the name.
/// </summary>
/// <param name="Luid">The adapter's LUID: a join key within one reading only (it changes after a restart or a driver restart), never stored.</param>
/// <param name="Integrated">The platform's own integrated-graphics flag (DXCore <c>IsIntegrated</c>), never inferred from a vendor or a name.</param>
/// <param name="Hardware">False for a software adapter (DXCore <c>IsHardware</c>).</param>
public sealed record GpuAdapterFact(
    string Luid,
    string? Name,
    int? VendorId,
    int? DeviceId,
    int? RevisionId,
    bool? Integrated,
    bool? Hardware,
    string? DriverVersion,
    ulong? DedicatedMemoryBytes)
{
    /// <summary>The PCI identity as <c>VVVV:DDDD</c> (and <c>rev RR</c>), or <c>null</c> when it was not read. Stable across restarts, unlike the LUID.</summary>
    public string? PciIdentity => VendorId is { } v && DeviceId is { } d
        ? string.Create(CultureInfo.InvariantCulture, $"{v:X4}:{d:X4}") + (RevisionId is { } r ? string.Create(CultureInfo.InvariantCulture, $" rev {r:X2}") : string.Empty)
        : null;

    /// <summary>The maker's name from the PCI vendor id (NVIDIA, AMD, Intel), or <c>null</c> for another or an unread id.</summary>
    public string? Maker => VendorId switch
    {
        GpuRoles.NvidiaVendorId => "NVIDIA",
        GpuRoles.AmdVendorId => "AMD",
        GpuRoles.IntelVendorId => "Intel",
        _ => null,
    };
}

/// <summary>One adapter with its role.</summary>
/// <param name="HighPerformanceRank">Its place in Windows' high-performance order (0 = first), or <c>null</c> when the order was not read or does not list it.</param>
/// <param name="DisplaysDriven">How many active display outputs it drives, or <c>null</c> when the display list could not be read.</param>
public sealed record GpuRoleEntry(GpuAdapterFact Adapter, GpuRole Role, int? HighPerformanceRank, int? DisplaysDriven);

/// <summary>
/// The roles of every graphics adapter and the gaming one, with the reason. <see cref="Gaming"/> is <c>null</c> whenever it could not be established: the reason is then in <see cref="Basis"/> and
/// <see cref="Explanation"/>, and every hardware adapter's role is <see cref="GpuRole.Unknown"/>.
/// </summary>
/// <param name="Problems">What could not be read, in Windows' or the reader's words (for the log and the command line).</param>
public sealed record GpuRoleAssessment(IReadOnlyList<GpuRoleEntry> Adapters, GpuRoleEntry? Gaming, GpuRoleBasis Basis, string Explanation, IReadOnlyList<string> Problems)
{
    /// <summary>Whether the gaming adapter is known.</summary>
    public bool GamingKnown => Gaming is not null;
}

/// <summary>
/// The GPU role rule (1.0 P1; research 05-F.2, final audit 12 §10). Pure: the readings come in as arguments.
/// <list type="bullet">
/// <item>One hardware adapter: it is the gaming one.</item>
/// <item>Several: the gaming one is the first hardware adapter in Windows' high-performance order (<c>IDXCoreAdapterList::Sort(Hardware, HighPerformance)</c>), the adapter Windows gives an application that asks
/// for high performance. If that order cannot be read, a hardware or integrated flag is missing, or Windows ranks an integrated adapter first while a discrete one is present, the role is
/// <see cref="GpuRole.Unknown"/>: nothing is guessed, and in particular the enumeration order and the adapter names are never used.</item>
/// <item>Every other adapter drives displays (<see cref="GpuRole.DisplayOnly"/>) or not (<see cref="GpuRole.Idle"/>).</item>
/// </list>
/// The rule is checked by model tests only; on a real hybrid it is not proven yet (hardware procedures HW-R1 and HW-R2, which the owner runs).
/// </summary>
public static class GpuRoles
{
    public const int NvidiaVendorId = 0x10DE;
    public const int AmdVendorId = 0x1002;
    public const int IntelVendorId = 0x8086;

    /// <param name="adapters">Windows' graphics adapters, or <c>null</c> when the list could not be read.</param>
    /// <param name="highPerformanceOrder">The adapters' LUIDs in Windows' high-performance order, or <c>null</c> when it could not be read.</param>
    /// <param name="displayAdapters">The LUID of the adapter driving each active display output (one entry per output), or <c>null</c> when the display list could not be read.</param>
    /// <param name="problems">What could not be read, carried into the assessment.</param>
    public static GpuRoleAssessment Assess(
        IReadOnlyList<GpuAdapterFact>? adapters,
        IReadOnlyList<string>? highPerformanceOrder,
        IReadOnlyList<string>? displayAdapters,
        IReadOnlyList<string>? problems = null)
    {
        var noted = problems ?? [];
        if (adapters is null)
        {
            return new([], null, GpuRoleBasis.AdaptersUnreadable, Describe(GpuRoleBasis.AdaptersUnreadable, null), noted);
        }

        int? Rank(GpuAdapterFact a)
        {
            if (highPerformanceOrder is null)
            {
                return null;
            }

            var at = IndexOf(highPerformanceOrder, a.Luid);
            return at < 0 ? null : at;
        }

        int? Driven(GpuAdapterFact a) => displayAdapters?.Count(d => string.Equals(d, a.Luid, StringComparison.OrdinalIgnoreCase));

        var hardware = adapters.Where(a => a.Hardware == true).ToList();
        var kindUnknown = adapters.Any(a => a.Hardware is null);
        GpuAdapterFact? gaming = null;
        GpuRoleBasis basis;

        if (hardware.Count == 0 && !kindUnknown)
        {
            basis = GpuRoleBasis.NoHardwareAdapter;
        }
        else if (hardware.Count == 1 && !kindUnknown)
        {
            gaming = hardware[0];
            basis = GpuRoleBasis.SingleHardwareAdapter;
        }
        else if (kindUnknown || hardware.Any(a => a.Integrated is null))
        {
            basis = GpuRoleBasis.KindUnreadable;
        }
        else if (highPerformanceOrder is null || hardware.Any(a => Rank(a) is null))
        {
            // The order Windows gave must rank every hardware adapter; one it leaves out can't be placed.
            basis = GpuRoleBasis.OrderUnreadable;
        }
        else
        {
            var first = hardware.OrderBy(a => Rank(a)!.Value).First();
            if (first.Integrated == true && hardware.Any(a => a.Integrated == false))
            {
                basis = GpuRoleBasis.OrderContradicts;
            }
            else
            {
                gaming = first;
                basis = GpuRoleBasis.WindowsHighPerformanceOrder;
            }
        }

        var entries = adapters.Select(a =>
        {
            var driven = Driven(a);
            var role = ReferenceEquals(a, gaming) ? GpuRole.Gaming
                : gaming is null && a.Hardware != false && basis != GpuRoleBasis.NoHardwareAdapter ? GpuRole.Unknown
                : driven is null ? GpuRole.Unknown
                : driven > 0 ? GpuRole.DisplayOnly
                : GpuRole.Idle;
            return new GpuRoleEntry(a, role, Rank(a), driven);
        }).ToList();

        var gamingEntry = entries.FirstOrDefault(e => e.Role == GpuRole.Gaming);
        return new(entries, gamingEntry, basis, Describe(basis, gamingEntry), noted);
    }

    /// <summary>The reason in English (the command line and the engine's detail lines; the window words it in its own language from <see cref="GpuRoleBasis"/>).</summary>
    public static string Describe(GpuRoleBasis basis, GpuRoleEntry? gaming) => basis switch
    {
        GpuRoleBasis.SingleHardwareAdapter => $"Games run on {Name(gaming)}: it is this PC's only hardware graphics adapter.",
        GpuRoleBasis.WindowsHighPerformanceOrder => $"Games run on {Name(gaming)}: Windows ranks it first for high performance, the adapter it gives a game that asks for one.",
        GpuRoleBasis.AdaptersUnreadable => "Couldn't tell which graphics adapter games run on: Windows' list of graphics adapters couldn't be read.",
        GpuRoleBasis.NoHardwareAdapter => "Windows lists no hardware graphics adapter here (only a software one), so no adapter runs games.",
        GpuRoleBasis.KindUnreadable => "Couldn't tell which graphics adapter games run on: Windows didn't say for every adapter whether it is hardware and whether it is integrated.",
        GpuRoleBasis.OrderUnreadable => "Couldn't tell which graphics adapter games run on: this PC has more than one, and Windows' high-performance order couldn't be read.",
        GpuRoleBasis.OrderContradicts => "Couldn't tell which graphics adapter games run on: Windows ranks the integrated adapter first for high performance although a discrete one is present, so Mesura doesn't guess.",
        _ => basis.ToString(),
    };

    private static string Name(GpuRoleEntry? entry) => entry?.Adapter.Name ?? entry?.Adapter.PciIdentity ?? "the graphics adapter";

    private static int IndexOf(IReadOnlyList<string> list, string luid)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], luid, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }
}
