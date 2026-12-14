using System.Text.Json;
using Mesura.Core.Facts;
using Mesura.Core.GpuControl;
using Mesura.Core.Raw;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.GpuRoleRule;

/// <summary>
/// 1.0 F6 (F6-01): <c>mesura gpu graphics --json</c> reports the Graphics page's facts read only, in a shape that is versioned and never renamed within a schema. Models only.
/// </summary>
public sealed class F6GraphicsReportTests
{
    private static GpuAdapterFact Gpu(string luid, string name, int vendor, bool integrated) => new(luid, name, vendor, 0x1000, 0, integrated, true, "1.0", 0);

    private static GraphicsReport Report(IReadOnlyList<DriftFinding>? drift = null)
    {
        var nvidia = Gpu("N", "NVIDIA GeForce RTX 4070", GpuRoles.NvidiaVendorId, integrated: false);
        var roles = GpuRoles.Assess([nvidia], null, ["N"]);
        var display = new GraphicsDisplay("N", "Monitor", Internal: false, new RefreshRate(60, 1), 144);
        var overview = GraphicsOverviewBuilder.Build(roles, [display], new GraphicsVrr(null, ["not read"]), "enabled", RegistryReading.Missing);
        return GraphicsReport.From(overview, drift ?? [], WindowsCatalog.IsHeldBack, ["a note"]);
    }

    [Fact]
    public void The_json_shape_is_schema_1_read_only_and_its_top_level_names_are_pinned()
    {
        using var json = JsonDocument.Parse(Report().ToJson());
        var root = json.RootElement;

        Assert.Equal(
            ["schema", "readOnly", "roles", "displays", "vrr", "vrrNotes", "windows", "findings", "drift", "validation", "problems"],
            root.EnumerateObject().Select(p => p.Name));
        Assert.Equal(1, root.GetProperty("schema").GetInt32());
        Assert.True(root.GetProperty("readOnly").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("vrr").ValueKind);   // unread stays unread, never "off"
        Assert.Equal(["scheduling", "windowedOptimizations", "variableRefreshRate", "autoHdr", "raw"], root.GetProperty("windows").EnumerateObject().Select(p => p.Name));
        Assert.Equal("NotSet", root.GetProperty("windows").GetProperty("windowedOptimizations").GetString());   // an absent token without a build is "default not known", as on the page
        Assert.Contains(root.GetProperty("findings").EnumerateArray(), f => f.GetProperty("code").GetString() == GraphicsOverviewBuilder.FindingRefreshBelowMax);
        Assert.Equal(["operationId", "maker", "status", "procedure", "heldBackNow", "revalidationPending", "releasedUnvalidated", "sentence"],
            root.GetProperty("validation")[0].EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public void Every_graphics_writer_is_listed_once_with_its_status_and_none_is_reported_validated_that_the_table_does_not_say()
    {
        var validation = Report().Validation;

        var expected = GraphicsValidation.Entries.Select(e => e.OperationId).Concat(GraphicsValidation.CommandLineEntries.Select(e => e.OperationId)).Append(GraphicsValidation.NvidiaPerGame.OperationId);
        Assert.Equal(expected, validation.Select(v => v.OperationId));
        Assert.All(validation, v => Assert.Equal(GraphicsValidation.For(v.OperationId)!.Status.ToString(), v.Status));
        Assert.All(validation, v => Assert.Equal(GraphicsValidation.Sentence(v.OperationId), v.Sentence));

        // With every switch off (as tests run), each catalog writer not validated in this version is held back now; since F5-02 (D1) so are the command-line SAM and FreeSync writes and
        // Anti-Lag; per-game NVIDIA is withdrawn (Q-1).
        Assert.All(validation.Where(v => GraphicsValidation.Entries.Any(e => e.OperationId == v.OperationId)), v => Assert.Equal(WindowsCatalog.IsHeldBack(v.OperationId), v.HeldBackNow));
        Assert.All(validation.Where(v => GraphicsValidation.Entries.Any(e => e.OperationId == v.OperationId)), v => Assert.True(v.HeldBackNow));
        Assert.All(validation.Where(v => v.OperationId.StartsWith("cli.", StringComparison.Ordinal)), v => Assert.True(v.HeldBackNow));
        Assert.All(validation.Where(v => v.OperationId.StartsWith("cli.", StringComparison.Ordinal)), v => Assert.Equal(GraphicsValidation.CommandLineWriteHeldBack("amd", v.OperationId["cli.amd-".Length..]), v.HeldBackNow));
        Assert.True(validation.Single(v => v.OperationId == GraphicsValidation.NvidiaPerGame.OperationId).HeldBackNow);
        Assert.DoesNotContain(validation, v => v.Status == nameof(ValidationStatus.HardwareValidated) && v.OperationId != "gpu.amd-anti-lag-on");
    }

    [Fact]
    public void The_text_says_it_changed_nothing_and_names_unread_values_as_unread()
    {
        var text = Report().ToText();

        Assert.StartsWith("Graphics (read only; nothing was changed).", text, StringComparison.Ordinal);
        Assert.Contains("Variable refresh: not read (not read).", text, StringComparison.Ordinal);
        Assert.Contains("Auto HDR", text, StringComparison.Ordinal);
        Assert.Contains("(shown only)", text, StringComparison.Ordinal);   // OD-4: a fact, never a setting
        Assert.Contains("(note) a note", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_drift_finding_carries_its_run_operation_and_offers()
    {
        var finding = new DriftFinding(DriftFindings.Changed, "20261204T120000Z-windows-apply", null, "gpu.nvidia-power-max", [], [DriftOffer.Replan], "Mesura set it to X; it is Y now.");

        var drift = Assert.Single(Report([finding]).Drift);

        Assert.Equal((DriftFindings.Changed, "20261204T120000Z-windows-apply", "gpu.nvidia-power-max", "Mesura set it to X; it is Y now."), (drift.Code, drift.RunId, drift.OperationId, drift.Text));
        Assert.Equal(["Replan"], drift.Offers);
    }
}
