using System.Globalization;
using System.Text.RegularExpressions;
using Mesura.Core.GpuControl;

namespace Mesura.Platform.Windows.Gpu;

/// <summary>An AMD driver GPU's PCI identity as Mesura reads it from ADLX, and where it came from.</summary>
/// <param name="Source"><c>ids</c> (ADLX <c>VendorId</c>/<c>DeviceId</c>/<c>RevisionId</c>), or <c>pnp</c> (parsed from ADLX's PnP string when the ids were not usable).</param>
public sealed record AmdPciIdentity(int VendorId, int DeviceId, int? RevisionId, string Source)
{
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{VendorId:X4}:{DeviceId:X4}") + (RevisionId is { } r ? string.Create(CultureInfo.InvariantCulture, $" rev {r:X2}") : string.Empty) + $" (from {Source})";
}

/// <summary>
/// The PCI identity of a GPU in ADLX's list, the one key by which the gaming adapter Windows names is found there (1.0 P1). ADLX documents <c>VendorId</c> and <c>DeviceId</c> as "four hexadecimal
/// digits" (ISystem.h) and AMD's own SDK test expects <c>VendorId() == "1002"</c>; a leading <c>0x</c> and the case of the digits are accepted, anything else is not a number. The PnP string
/// (<c>PCI\VEN_1002&amp;DEV_7550&amp;SUBSYS_…&amp;REV_C0\…</c>) is the second source: used when the ids are missing or not hexadecimal, and, when both can be read, they must agree, or the identity
/// is not trusted at all. Nothing here guesses: an identity that can't be read is <c>null</c> with the reason, and such a GPU never matches.
/// </summary>
public static partial class AmdGpuIdentity
{
    [GeneratedRegex(@"VEN_(?<ven>[0-9A-Fa-f]{4})&DEV_(?<dev>[0-9A-Fa-f]{4})(?:&SUBSYS_[0-9A-Fa-f]{8})?(?:&REV_(?<rev>[0-9A-Fa-f]{2}))?", RegexOptions.CultureInvariant)]
    private static partial Regex PnpIds();

    public static AmdPciIdentity? Of(AmdGpuReport gpu, out string? problem)
    {
        ArgumentNullException.ThrowIfNull(gpu);
        return Of(gpu.VendorId, gpu.DeviceId, gpu.RevisionId, gpu.PnpString, out problem);
    }

    /// <summary>The same from the ids as ADLX gives them (the AMD writer reads them from the GPU it is about to change, 1.0 P4).</summary>
    public static AmdPciIdentity? Of(string? vendorId, string? deviceId, string? revisionId, string? pnpString, out string? problem)
    {
        var gpu = new { VendorId = vendorId, DeviceId = deviceId, RevisionId = revisionId, PnpString = pnpString };
        problem = null;
        var fromIds = Hex(gpu.VendorId) is { } v && Hex(gpu.DeviceId) is { } d ? new AmdPciIdentity(v, d, Hex(gpu.RevisionId), "ids") : null;
        var match = gpu.PnpString is { } pnp ? PnpIds().Match(pnp) : null;
        var fromPnp = match is { Success: true }
            ? new AmdPciIdentity(Hex(match.Groups["ven"].Value)!.Value, Hex(match.Groups["dev"].Value)!.Value, match.Groups["rev"].Success ? Hex(match.Groups["rev"].Value) : null, "pnp")
            : null;

        if (fromIds is not null && fromPnp is not null
            && (fromIds.VendorId != fromPnp.VendorId || fromIds.DeviceId != fromPnp.DeviceId || (fromIds.RevisionId is { } a && fromPnp.RevisionId is { } b && a != b)))
        {
            problem = $"ADLX's ids ({fromIds}) and its PnP string ({fromPnp}) disagree, so the identity is not trusted.";
            return null;
        }

        if (fromIds is null && fromPnp is null)
        {
            problem = $"ADLX gave no usable PCI identity (VendorId '{gpu.VendorId ?? "none"}', DeviceId '{gpu.DeviceId ?? "none"}', PnP string {(gpu.PnpString is null ? "none" : "without VEN_/DEV_")}).";
            return null;
        }

        // The ids are the documented source; the revision the PnP string carries fills in only when the ids gave none.
        return fromIds is not null ? fromIds with { RevisionId = fromIds.RevisionId ?? fromPnp?.RevisionId } : fromPnp;
    }

    /// <summary>Whether this ADLX GPU is the adapter Windows lists: the same vendor and device and, where both sides give one, the same revision. An unreadable identity never matches.</summary>
    public static bool Matches(AmdGpuReport gpu, GpuAdapterFact adapter) => Matches(Of(gpu, out _), adapter);

    /// <summary>Whether an identity read from ADLX is the adapter Windows lists; <c>null</c> (unreadable) never matches.</summary>
    public static bool Matches(AmdPciIdentity? id, GpuAdapterFact adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        return id is not null && adapter.VendorId is { } vendor && adapter.DeviceId is { } device
            && id.VendorId == vendor && id.DeviceId == device
            && (id.RevisionId is not { } revision || adapter.RevisionId is not { } wanted || revision == wanted);
    }

    /// <summary>
    /// A PnP string without its instance part (<c>PCI\VEN_…&amp;REV_C0\4&amp;…</c> becomes <c>PCI\VEN_…&amp;REV_C0</c>): the instance part identifies one device in one PC and is not needed to read
    /// the model identity, so diagnostics leave it out. A string without an instance part is returned as it is.
    /// </summary>
    public static string? WithoutInstance(string? pnp)
    {
        if (pnp is null)
        {
            return null;
        }

        var first = pnp.IndexOf('\\', StringComparison.Ordinal);
        var second = first < 0 ? -1 : pnp.IndexOf('\\', first + 1);
        return second > 0 ? pnp[..second] : pnp;
    }

    /// <summary>Four (or two, for a revision) hexadecimal digits, with or without <c>0x</c>; anything else is not an id.</summary>
    internal static int? Hex(string? text)
    {
        var digits = text?.Trim();
        if (string.IsNullOrEmpty(digits))
        {
            return null;
        }

        if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            digits = digits[2..];
        }

        return digits.Length is > 0 and <= 4 && digits.All(char.IsAsciiHexDigit)
            && int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) ? value : null;
    }
}
