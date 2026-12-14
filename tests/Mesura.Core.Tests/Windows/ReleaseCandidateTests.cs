using System.Text.Json.Nodes;
using Mesura.Core.GpuControl;
using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// 1.0 P7, release-candidate checks: the catalog schema step and what it keeps, the guided Windows graphics entry giving way to its replacement, the honest validation labels (OD-5), and that what
/// 0.9 recorded still reads and undoes. Models and files only.
/// </summary>
public sealed class ReleaseCandidateTests
{
    [Fact]
    public void Schema_6_is_the_built_in_one_and_a_schema_5_catalog_still_parses_unchanged()
    {
        Assert.Equal(6, WindowsCatalog.CurrentSchema);
        Assert.Equal(5, WindowsCatalog.OldestUsableSchema);
        Assert.Contains("\"schemaVersion\": 6", WindowsCatalog.BuiltInJson(), StringComparison.Ordinal);

        // What an edited copy made by 0.9 looks like: the same entries, schema 5. Every entry means the same here.
        var nine = WindowsCatalog.Parse(WindowsCatalog.BuiltInJson().Replace("\"schemaVersion\": 6", "\"schemaVersion\": 5", StringComparison.Ordinal));
        Assert.Equal(WindowsCatalog.Default.Operations.Select(o => o.Id), nine.Operations.Select(o => o.Id));
        Assert.Throws<FormatException>(() => WindowsCatalog.Parse(WindowsCatalog.BuiltInJson().Replace("\"schemaVersion\": 6", "\"schemaVersion\": 7", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_guided_graphics_entry_stays_until_its_replacement_is_in_the_catalog()
    {
        Assert.NotNull(WindowsCatalog.Default.ById("display.graphics-defaults"));   // the tokens are held back: the guide is what the product has
        Assert.Null(WindowsCatalog.Full.ById("display.graphics-defaults"));      // with them (released, or switched on to validate them), the guide gives way
        Assert.NotNull(WindowsCatalog.Full.ById("display.windowed-optimizations-on"));
    }

    [Fact]
    public void No_writer_claims_a_validation_that_does_not_cover_this_version()
    {
        var antiLag = GraphicsValidation.For("gpu.amd-anti-lag-on")!;
        Assert.Equal(ValidationStatus.HardwareValidated, antiLag.Status);
        Assert.True(antiLag.RevalidationPending);          // 1.0 changed its write order (P2) and targeting (P1): HW-A1 again (OD-5 × existing functions)
        Assert.False(antiLag.ValidatedInThisVersion);

        // Today nothing of Graphics is validated in this version; a writer becomes so only by the owner's hardware procedure, never by a test.
        Assert.DoesNotContain(GraphicsValidation.Entries, e => e.ValidatedInThisVersion);
        Assert.All(GraphicsValidation.Entries.Where(e => e.OperationId != antiLag.OperationId), e => Assert.Equal(ValidationStatus.ModelVerified, e.Status));
    }

    [Fact]
    public void An_anti_lag_change_recorded_by_0_9_still_reads_and_undoes_from_its_history_file()
    {
        // The record as 0.9 wrote it: the AMD writer's own id in 0.6's form (milliseconds), on/off, no 1.0 fields.
        var change = new RecordedChange(ChangeKind.GpuFeature, "AMD Radeon RX 9070 XT: Anti-Lag", null, "20261104T120000123Z-gpu-antilag", "amd antilag", null, "off", "on");
        var step = new WindowsOpOutcome("gpu.amd-anti-lag-on", "Turn on AMD Radeon Anti-Lag (the original)", WindowsOpStatus.Applied, "Applied.", Activation.Immediate, [change]);
        var json = JsonNode.Parse(SetupRun.Create("20261104T120000Z-windows-apply", "windows-apply", null, "2026-11-04T12:00:00Z", "2026-11-04T12:00:01Z", [], [], [step]).ToJson())!;
        foreach (var (parent, name) in json.AsObject().DescendantsWithName("token", "tokenBefore", "tokenAfter"))
        {
            parent.AsObject().Remove(name);
        }

        var read = Assert.Single(SetupRun.FromJson(json.ToJsonString()).WindowsSteps);
        Assert.Equal(change, read.Changes.Single());

        // Undo goes to the AMD writer by the record's id, with the product's catalog trusted; it is not refused for the new targeting rules (undo isn't role-gated).
        var pc = new FakeWindows { Gpu = new GpuFeatureReading(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, true, true, 0, null, GpuTarget.NotGaming) };
        var reverted = new WindowsConfigurator(pc, pc, WindowsCatalog.Default).Revert([read], new MemoryJournal()).Single();
        Assert.Equal(WindowsOpStatus.Reverted, reverted.Status);
        Assert.Equal("gpu undo 20261104T120000123Z-gpu-antilag", pc.Writes[^1]);
    }

    [Theory]
    [InlineData("nvidia", "power-mode", "graphics-nvidia")]
    [InlineData("nvidia", "frame-limit", "graphics-nvidia")]
    [InlineData("nvidia", "vsync", "graphics-nvidia")]
    [InlineData("amd", "frtc", "graphics-amd")]
    [InlineData("amd", "antilag", "graphics-amd")]
    [InlineData("amd", "sam", "graphics-amd")]
    [InlineData("amd", "freesync", "graphics-amd")]
    public void Command_line_writes_not_validated_on_hardware_are_held_back_like_their_catalog_operations(string vendor, string feature, string? expected)
    {
        // OD-5 covers every way into a writer: the CLI writes of P3 (NVIDIA) and P4 (FRTC) need the same switch as their operations; since F5-02 (owner decision D1) so do the 0.6 CLI
        // writes (Anti-Lag, SAM, FreeSync): none is validated on hardware in this version.
        Assert.Equal(expected, GraphicsValidation.CommandLineSwitch(vendor, feature));
        Assert.Equal(expected is not null && !Mesura.Core.Support.Experimental.Enabled(expected), GraphicsValidation.CommandLineWriteHeldBack(vendor, feature));
    }
}

internal static class JsonNodeNames
{
    /// <summary>Every property (at any depth) with one of the names, as (parent, name) pairs collected before any is removed.</summary>
    public static IReadOnlyList<(JsonNode Parent, string Name)> DescendantsWithName(this JsonObject root, params string[] names)
    {
        var found = new List<(JsonNode, string)>();
        void Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o:
                    foreach (var (key, value) in o.ToList())
                    {
                        if (names.Contains(key, StringComparer.OrdinalIgnoreCase))
                        {
                            found.Add((o, key));
                        }

                        Walk(value);
                    }

                    break;
                case JsonArray a:
                    foreach (var item in a)
                    {
                        Walk(item);
                    }

                    break;
            }
        }

        Walk(root);
        return found;
    }
}
