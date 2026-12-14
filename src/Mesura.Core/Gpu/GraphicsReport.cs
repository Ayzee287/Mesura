using System.Text.Json;
using System.Text.Json.Serialization;
using Mesura.Core.Windows;

namespace Mesura.Core.GpuControl;

/// <summary>One drift or condition finding as the report gives it: its code, the run that owns the change, the operation, what it offers and the English sentence.</summary>
public sealed record GraphicsReportDrift(string Code, string RunId, string OperationId, IReadOnlyList<string> Offers, string Text);

/// <summary>One graphics writer's validation as the report gives it: its status (OD-5, 09-K.1), the procedure that would raise it, whether it is held back now, and the sentence every surface uses.</summary>
public sealed record GraphicsReportValidation(string OperationId, string Maker, string Status, string Procedure, bool HeldBackNow, bool RevalidationPending, bool ReleasedUnvalidated, string Sentence);

/// <summary>
/// 1.0 F6 (F6-01): what <c>mesura gpu graphics [--json]</c> reports, the same facts as the Graphics page: adapters with their roles, displays, variable refresh, Windows' graphics settings with their
/// raw value and what it means, the findings, the drift findings of what Mesura changed, and every graphics writer's validation status. It holds readings only: nothing in it can change the PC. The
/// JSON shape is versioned by <see cref="Schema"/>; a field is never renamed or removed within a schema (a test pins the names).
/// </summary>
public sealed record GraphicsReport(
    int Schema,
    bool ReadOnly,
    GpuRoleAssessment Roles,
    IReadOnlyList<GraphicsDisplay> Displays,
    VrrAssessment? Vrr,
    IReadOnlyList<string> VrrNotes,
    WindowsGraphicsFacts Windows,
    IReadOnlyList<GraphicsFinding> Findings,
    IReadOnlyList<GraphicsReportDrift> Drift,
    IReadOnlyList<GraphicsReportValidation> Validation,
    IReadOnlyList<string> Problems)
{
    /// <summary>The version of the JSON shape.</summary>
    public const int CurrentSchema = 1;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The report from the page's own readings (<paramref name="heldBack"/>: whether an operation is held back now, <see cref="WindowsCatalog.IsHeldBack"/> in the product).</summary>
    public static GraphicsReport From(GraphicsOverview overview, IReadOnlyList<DriftFinding> drift, Func<string, bool> heldBack, IReadOnlyList<string>? problems = null)
    {
        ArgumentNullException.ThrowIfNull(overview);
        ArgumentNullException.ThrowIfNull(drift);
        ArgumentNullException.ThrowIfNull(heldBack);
        return new GraphicsReport(
            CurrentSchema,
            ReadOnly: true,
            overview.Roles,
            overview.Displays,
            overview.Vrr.Assessment,
            overview.Vrr.Notes,
            overview.Windows,
            overview.Findings,
            [.. drift.Select(d => new GraphicsReportDrift(d.Code, d.RunId, d.OperationId, [.. d.Offers.Select(o => o.ToString())], d.English))],
            Validations(heldBack),
            problems ?? []);
    }

    /// <summary>
    /// Every graphics writer's status, in one list: the catalog operations (held back while their switch is off), the command-line writes released before 1.0 (held back with the AMD switch since
    /// F5-02, owner decision D1), and per-game NVIDIA (withdrawn by owner decision Q-1: never written, so always "held back now"). Statuses are only ever raised by the owner (OD-5); this list reports them.
    /// </summary>
    public static IReadOnlyList<GraphicsReportValidation> Validations(Func<string, bool> heldBack)
    {
        ArgumentNullException.ThrowIfNull(heldBack);
        static GraphicsReportValidation Line(GraphicsValidationEntry e, bool held) =>
            new(e.OperationId, e.Maker, e.Status.ToString(), e.Procedure, held, e.RevalidationPending, e.ReleasedUnvalidated, GraphicsValidation.Sentence(e));

        return
        [
            .. GraphicsValidation.Entries.Select(e => Line(e, heldBack(e.OperationId))),
            .. GraphicsValidation.CommandLineEntries.Select(e => Line(e, GraphicsValidation.CommandLineWriteHeldBack("amd", e.OperationId["cli.amd-".Length..]))),
            Line(GraphicsValidation.NvidiaPerGame, true),
        ];
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    /// <summary>The report in English for a terminal: the same content as the JSON, in sentences.</summary>
    public string ToText()
    {
        var lines = new List<string> { "Graphics (read only; nothing was changed).", "" };
        lines.Add($"Games run on: {(Roles.Gaming is { } g ? g.Adapter.Name ?? g.Adapter.PciIdentity ?? "an adapter without a name" : "not established")} ({Roles.Basis}). {Roles.Explanation}".TrimEnd());
        foreach (var a in Roles.Adapters)
        {
            lines.Add($"  {a.Adapter.Name ?? a.Adapter.PciIdentity ?? "(no name)"}: {a.Role}{(a.Adapter.DriverVersion is { } v ? $", driver {v}" : "")}");
        }

        lines.Add("");
        lines.Add(Displays.Count == 0 ? "Displays: none read." : "Displays:");
        foreach (var d in Displays)
        {
            var hz = d.Refresh is { } r ? $"{(double)r.Numerator / r.Denominator:0.##} Hz" : "refresh unread";
            lines.Add($"  {d.Name ?? "(no name)"}: {hz}{(d.HighestOfferedHz is { } h ? $", highest offered {h} Hz" : "")}");
        }

        lines.Add("");
        lines.Add(Vrr is { } vrr ? $"Variable refresh: {vrr.Summary}" : $"Variable refresh: not read{(VrrNotes.Count > 0 ? $" ({string.Join(" ", VrrNotes)})" : "")}.");
        foreach (var v in Vrr?.Displays ?? [])
        {
            lines.Add($"  {v.Fact.Vendor} display {v.Fact.Index} {v.Fact.Name}: {v.State}");
        }

        lines.Add("");
        lines.Add($"Windows: hardware-accelerated GPU scheduling {Windows.Scheduling ?? "unread"}; optimizations for windowed games {Windows.WindowedOptimizations}; variable refresh rate {Windows.VariableRefreshRate}; Auto HDR {Windows.AutoHdr} (shown only).");
        lines.Add($"  Stored value: {(Windows.Raw is { Length: > 0 } raw ? raw : "(none)")}");

        lines.Add("");
        lines.Add(Findings.Count + Drift.Count == 0 ? "Findings: none." : "Findings:");
        lines.AddRange(Findings.Select(f => $"  - {f.English}"));
        lines.AddRange(Drift.Select(d => $"  - {d.Text} (run {d.RunId}; offers: {string.Join(", ", d.Offers)})"));

        lines.Add("");
        lines.Add("Validation of Mesura's graphics writers:");
        lines.AddRange(Validation.Select(v => $"  {v.OperationId}: {v.Sentence}{(v.HeldBackNow ? " Held back now." : "")}"));
        lines.AddRange(Problems.Select(p => $"(note) {p}"));
        return string.Join(Environment.NewLine, lines);
    }
}
