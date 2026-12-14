using System.Globalization;
using Mesura.Core.GpuControl;
using Mesura.Core.Setup;
using Mesura.Core.Support;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// 1.0 F0 (F4-01, owner-approved): "Optimizations for windowed games" restore-default behaviour. A missing token is Windows' default only on the one build where it was observed (Windows 11 25H2
/// 26200.9457, HW-W1-2); there it reads On and nothing is written. Elsewhere it is "default not known" and nothing is written. An explicit 0 may become 1 (journal-first, exact undo); an explicit 1
/// writes nothing; a malformed value is unknown. The token is never deleted, SwapEffectUpgradeCache is never touched, other tokens are kept. In-memory Windows only.
/// </summary>
public sealed class TokenDefaultTests
{
    private const string Value = @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings";
    private const string Ubr = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\UBR";
    private const string Windowed = "display.windowed-optimizations-on";

    private static WindowsOperation Op => WindowsCatalog.Full.ById(Windowed)!;

    private static FakeWindows Pc(string? raw, int build = 26200, int? revision = 9457)
    {
        var pc = new FakeWindows { Build = build };
        if (revision is { } r)
        {
            pc.Registry[Ubr] = (RegistryKind.DWord, r.ToString(CultureInfo.InvariantCulture));
        }

        if (raw is not null)
        {
            pc.Registry[Value] = (RegistryKind.String, raw);
        }

        return pc;
    }

    private static WindowsOpOutcome Apply(FakeWindows pc) =>
        HeldBackEngine.Unguarded(pc, pc).Apply([Op], TestContext.Current.CancellationToken, new MemoryJournal()).Single();

    private static WindowsOpOutcome Revert(FakeWindows pc, WindowsOpOutcome step) =>
        HeldBackEngine.Unguarded(pc, pc, WindowsCatalog.Default).Revert([step], new MemoryJournal()).Single();

    [Fact]
    public void The_table_holds_exactly_the_one_observed_build_and_governs_only_windowed_optimizations()
    {
        var seen = Assert.Single(TokenDefaults.Observed);
        Assert.Equal((RegistryTokenSetting.WindowedOptimizations, 26200, 9457, "1"), (seen.Key, seen.Build, seen.Revision, seen.Value));
        Assert.Contains("HW-W1-2", seen.Evidence, StringComparison.Ordinal);
        Assert.Equal(TokenDefaultKnowledge.NotGoverned, TokenDefaults.For(RegistryTokenSetting.VariableRefreshRate, 26200, 9457).Knowledge);
        Assert.Equal(TokenDefaultKnowledge.NotGoverned, TokenDefaults.For(RegistryTokenSetting.AutoHdr, 26200, 9457).Knowledge);
        Assert.Equal(TokenDefaultKnowledge.UnknownOnThisBuild, TokenDefaults.For(RegistryTokenSetting.WindowedOptimizations, 26200, null).Knowledge); // an unread revision never matches
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("AutoHDREnable=1;SwapEffectUpgradeCache=1;")]
    public void A_missing_token_on_the_confirmed_build_is_windows_default_on_and_nothing_is_written(string? raw)
    {
        var pc = Pc(raw);

        var evaluation = WindowsEvaluator.Evaluate(Op, pc);
        Assert.Equal(OperationState.Applied, evaluation.State);
        Assert.Contains("Windows' default: 1", Assert.Single(evaluation.Items).Current, StringComparison.Ordinal);

        var outcome = Apply(pc);
        Assert.Equal(WindowsOpStatus.AlreadyApplied, outcome.Status);
        Assert.Empty(pc.Writes);
        Assert.Empty(outcome.Changes);
        Assert.Equal(raw, pc.Registry.TryGetValue(Value, out var now) ? now.Value : null);
    }

    [Theory]
    [InlineData(26200, 9458)]   // the same build, another update revision
    [InlineData(26200, 9456)]
    [InlineData(26200, null)]   // the revision can't be read
    [InlineData(26100, 9457)]   // 24H2
    [InlineData(22631, 4890)]   // 23H2
    [InlineData(26300, 9457)]   // a later build
    public void A_missing_token_elsewhere_is_default_unknown_and_nothing_is_written(int build, int? revision)
    {
        foreach (var raw in new[] { null, "AutoHDREnable=1;" })
        {
            var pc = Pc(raw, build, revision);

            var evaluation = WindowsEvaluator.Evaluate(Op, pc);
            Assert.Equal(OperationState.Unknown, evaluation.State);
            Assert.Equal(Mesura.Core.Profiles.PlanReason.TokenDefaultUnknown, evaluation.ReasonCode);
            Assert.Equal(WindowsEvaluator.DefaultUnknown, Assert.Single(evaluation.Items).Current);

            var outcome = Apply(pc);
            Assert.Equal(WindowsOpStatus.Unknown, outcome.Status);
            Assert.Empty(pc.Writes);
            Assert.Equal(raw, pc.Registry.TryGetValue(Value, out var now) ? now.Value : null);
        }
    }

    [Theory]
    [InlineData(26200, 9457)]
    [InlineData(26100, 4061)] // an explicit 0 doesn't depend on knowing the default
    public void An_explicit_zero_becomes_one_journal_first_with_an_exact_undo_and_every_other_token_kept(int build, int revision)
    {
        const string Before = "AutoHDREnable=1;SwapEffectUpgradeEnable=0;SwapEffectUpgradeCache=1;VRROptimizeEnable=0;";
        var pc = Pc(Before, build, revision);
        var journaled = new List<string?>();
        var journal = new MemoryJournal { OnRecord = _ => journaled.Add(pc.Registry[Value].Value) };

        var outcome = HeldBackEngine.Unguarded(pc, pc).Apply([Op], TestContext.Current.CancellationToken, journal).Single();

        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        Assert.Equal([Before], journaled); // the record was kept before the write
        Assert.Equal("AutoHDREnable=1;SwapEffectUpgradeEnable=1;SwapEffectUpgradeCache=1;VRROptimizeEnable=0;", pc.Registry[Value].Value);
        var change = Assert.Single(outcome.Changes);
        Assert.Equal(("0", "1"), (change.TokenBefore, change.TokenAfter));

        Assert.Equal(WindowsOpStatus.Reverted, Revert(pc, outcome).Status);
        Assert.Equal(Before, pc.Registry[Value].Value); // byte for byte; the token is put back to 0, never deleted
    }

    [Fact]
    public void An_explicit_one_writes_nothing()
    {
        var pc = Pc("SwapEffectUpgradeEnable=1;SwapEffectUpgradeCache=1;");
        Assert.Equal(WindowsOpStatus.AlreadyApplied, Apply(pc).Status);
        Assert.Empty(pc.Writes);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("SwapEffectUpgradeEnable=0;SwapEffectUpgradeEnable=1;")]
    [InlineData("SwapEffectUpgradeEnable=0;;")]
    public void A_malformed_value_is_unknown_and_never_written(string raw)
    {
        var pc = Pc(raw);
        Assert.Equal(OperationState.Unknown, WindowsEvaluator.Evaluate(Op, pc).State);
        Assert.Equal(WindowsOpStatus.Unknown, Apply(pc).Status);
        Assert.Empty(pc.Writes);
        Assert.Equal(raw, pc.Registry[Value].Value);
    }

    [Fact]
    public void Nothing_in_the_catalog_writes_the_cache_token_and_an_edited_catalog_cannot()
    {
        Assert.DoesNotContain(WindowsCatalog.Full.Operations.SelectMany(o => o.RegistryTokens), t => t.Key.Equals("SwapEffectUpgradeCache", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(["1"], Op.RegistryTokens.Select(t => t.Value)); // restore-default writes 1 only; "absent" (a delete) isn't a value the operation can have
        var e = Assert.ThrowsAny<Exception>(() => WindowsCatalog.Parse("""
            { "kind": "Mesura.WindowsCatalog", "schemaVersion": 5, "operations": [ {
              "id": "x.token", "name": "x", "description": "x", "risk": "userPreference",
              "registryToken": [ { "hive": "HKCU", "path": "Software\\Microsoft\\DirectX\\UserGpuPreferences", "name": "DirectXUserGlobalSettings", "key": "SwapEffectUpgradeCache", "value": "1" } ] } ] }
            """));
        Assert.IsType<FormatException>(e);
    }

    [Theory]
    [InlineData(26200, 9457, WindowsGraphicsToken.DefaultOn)]
    [InlineData(26200, 9458, WindowsGraphicsToken.NotSet)]
    [InlineData(26100, 9457, WindowsGraphicsToken.NotSet)]
    public void The_graphics_page_names_windows_default_only_on_the_confirmed_build(int build, int revision, WindowsGraphicsToken expected)
    {
        var none = new RegistryReading(false, false, null, null);
        var facts = GraphicsOverviewBuilder.Windows(null, none, build, revision);
        Assert.Equal(expected, facts.WindowedOptimizations);
        Assert.Equal(WindowsGraphicsToken.NotSet, facts.VariableRefreshRate); // only the governed token
        Assert.Equal(expected, GraphicsOverviewBuilder.Windows(null, new RegistryReading(true, true, RegistryKind.String, "AutoHDREnable=1;"), build, revision).WindowedOptimizations);
        Assert.Equal(WindowsGraphicsToken.Off, GraphicsOverviewBuilder.Windows(null, new RegistryReading(true, true, RegistryKind.String, "SwapEffectUpgradeEnable=0;"), build, revision).WindowedOptimizations);
        Assert.Equal(WindowsGraphicsToken.NotSet, GraphicsOverviewBuilder.Windows(null, none).WindowedOptimizations); // no build given: never a guess
    }
}

/// <summary>1.0 F0 (F0-04, F7-03): validation is worded from <see cref="GraphicsValidation"/> only; the experimental notice names exactly the switches that are on.</summary>
public sealed class ValidationSourceTests
{
    private static readonly string[] ValidationPhrases = ["held back until", "Not yet validated", "Not yet checked", "not yet verified", "validated on real", "validated on a real"];

    [Fact]
    public void No_catalog_text_carries_a_validation_sentence()
    {
        foreach (var op in WindowsCatalog.Full.Operations)
        {
            foreach (var text in new[] { op.Name, op.Description, op.Summary ?? "", op.Limitations ?? "" })
            {
                Assert.DoesNotContain(ValidationPhrases, p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    [Fact]
    public void Raising_a_status_changes_the_one_sentence()
    {
        var entry = GraphicsValidation.For("gpu.nvidia-power-max")!;
        Assert.Equal("Validation (NVIDIA): checked against a model only; held back until HW-N1, HW-N3, HW-N5 passes.", GraphicsValidation.Sentence(entry));
        Assert.Equal("Validation (NVIDIA): validated on real hardware.", GraphicsValidation.Sentence(entry with { Status = ValidationStatus.HardwareValidated }));
        Assert.Contains("so it is held back until HW-N1, HW-N3, HW-N5 passes again", GraphicsValidation.Sentence(entry with { Status = ValidationStatus.HardwareValidated, RevalidationPending = true }), StringComparison.Ordinal);
        Assert.False(GraphicsValidation.Releasable("gpu.amd-anti-lag-on"));   // F5-02 (D1): validated in an earlier version is not validated in this one
        Assert.Null(GraphicsValidation.Sentence("network.prefer-ipv4"));
    }

    [Theory]
    [InlineData("nvidia", "power-mode", "gpu.nvidia-power-max")]
    [InlineData("nvidia", "low-latency", "gpu.nvidia-low-latency-on")]
    [InlineData("nvidia", "vsync", "gpu.nvidia-vrr-set")]
    [InlineData("nvidia", "frame-limit", "gpu.nvidia-vrr-set")]
    [InlineData("amd", "frtc", "gpu.amd-frtc-vrr-cap")]
    [InlineData("amd", "sam", "gpu.amd-sam-on")]
    [InlineData("amd", "freesync", "gpu.amd-freesync-on")]
    [InlineData("amd", "antilag", "gpu.amd-anti-lag-on")]
    public void The_command_line_writers_find_each_settings_own_entry(string vendor, string feature, string operationId) =>
        Assert.Equal(operationId, GraphicsValidation.ForSetting(vendor, feature)?.OperationId);

    [Fact]
    public void Every_entry_is_worded_per_maker_and_names_its_procedure_while_held_back()
    {
        foreach (var entry in GraphicsValidation.Entries)
        {
            var sentence = GraphicsValidation.Sentence(entry);
            Assert.StartsWith($"Validation ({entry.Maker}): ", sentence, StringComparison.Ordinal);
            if (!entry.ValidatedInThisVersion)
            {
                Assert.Contains(entry.Procedure, sentence, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void The_experimental_notice_names_exactly_the_switches_that_are_on()
    {
        Assert.Empty(Experimental.Active((string?)null));
        Assert.Empty(Experimental.Active("  "));
        Assert.Empty(Experimental.Active("something-else"));
        Assert.Equal([Experimental.GraphicsAmd], Experimental.Active("graphics-amd"));
        Assert.Equal([Experimental.GraphicsNvidia, Experimental.WindowsGraphicsTokens], Experimental.Active("windows-graphics-tokens; GRAPHICS-NVIDIA, bogus"));
        Assert.Equal(Experimental.Known, Experimental.Active("all"));

        Assert.Null(Experimental.Notice([]));
        var notice = Experimental.Notice([Experimental.GraphicsAmd, Experimental.NetworkAdapterTuning])!;
        Assert.Contains("graphics-amd, network-adapter-tuning", notice, StringComparison.Ordinal);
        Assert.Contains("doesn't make it validated or safe", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("graphics-nvidia", notice, StringComparison.Ordinal);
    }
}

/// <summary>1.0 F0 (F0-02, F0-03) at the engine: a pass reader can't authorise writes; a busy lock writes nothing; one transaction takes one lease and always lets it go.</summary>
public sealed class EngineLockAndPassTests
{
    private const string Value = @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings";

    private static WindowsOperation Vrr => WindowsCatalog.Full.ById("display.windows-vrr-on")!;

    private static FakeWindows Pc() => new() { DisplaySync = SyncFixtures.Met(GpuRoles.NvidiaVendorId) };

    private sealed class CountingLease(bool acquired) : IWriteLease
    {
        public bool Acquired => acquired;

        public string? Note => acquired ? null : "the command line, apply";

        public int Disposed { get; private set; }

        public void Dispose() => Disposed++;
    }

    /// <summary>A reader that says it is an evaluation pass (as the platform's pass reader does).</summary>
    private sealed class PassReader(FakeWindows inner) : ISystemReader, IEvaluationPass
    {
        public int Build => inner.Build;

        public bool IsElevated => inner.IsElevated;

        public UserContext User => inner.User;

        public bool? HasBattery => inner.HasBattery;

        public bool? ModernStandby => inner.ModernStandby;

        public bool? PolicyEdition => inner.PolicyEdition;

        public RegistryReading ReadRegistry(string hive, string path, string name) => inner.ReadRegistry(hive, path, name);

        public ServiceReading ReadService(string name) => inner.ReadService(name);

        public FeatureState ReadFeature(string name) => inner.ReadFeature(name);

        public FeatureState ReadTask(string path) => inner.ReadTask(path);

        public PowerReading ReadPower() => inner.ReadPower();

        public uint? ReadPowerSetting(string scheme, string subgroup, string setting) => inner.ReadPowerSetting(scheme, subgroup, setting);
    }

    [Fact]
    public void The_engine_refuses_an_evaluation_pass_reader()
    {
        var pc = Pc();
        Assert.Throws<ArgumentException>(() => HeldBackEngine.Unguarded(new PassReader(pc), pc));
    }

    [Fact]
    public void A_busy_lock_writes_nothing_journals_nothing_and_says_why()
    {
        var pc = Pc();
        var lease = new CountingLease(false);
        pc.Lease = lease;
        var journal = new MemoryJournal();

        var outcome = HeldBackEngine.Unguarded(pc, pc).Apply([Vrr], TestContext.Current.CancellationToken, journal).Single();

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.True(WriteLease.IsBusy(outcome.Detail), outcome.Detail);
        Assert.Contains("the command line, apply", outcome.Detail, StringComparison.Ordinal);
        Assert.Empty(outcome.Changes);
        Assert.Empty(pc.Writes);
        Assert.Equal("", journal.Text);
        Assert.False(pc.Registry.ContainsKey(Value));
        Assert.Equal(["apply"], pc.LeasePurposes);
        Assert.Equal(1, lease.Disposed);
    }

    [Fact]
    public void A_busy_lock_stops_an_undo_before_anything_is_written()
    {
        var pc = Pc();
        var applied = HeldBackEngine.Unguarded(pc, pc).Apply([Vrr], TestContext.Current.CancellationToken, new MemoryJournal()).Single();
        Assert.Equal(WindowsOpStatus.Applied, applied.Status);
        var writes = pc.Writes.Count;
        pc.Lease = new CountingLease(false);

        var undo = HeldBackEngine.Unguarded(pc, pc, WindowsCatalog.Default).Revert([applied], new MemoryJournal()).Single();

        Assert.Equal(WindowsOpStatus.Failed, undo.Status);
        Assert.True(WriteLease.IsBusy(undo.Detail), undo.Detail);
        Assert.Empty(undo.Changes);
        Assert.Equal(writes, pc.Writes.Count);
        Assert.Equal("VRROptimizeEnable=1;", pc.Registry[Value].Value);
        Assert.Equal(["apply", "undo"], pc.LeasePurposes);
    }

    [Fact]
    public void One_transaction_takes_one_lease_for_all_its_operations_and_lets_it_go_even_when_it_dies()
    {
        var pc = Pc();
        pc.Registry[Value] = (RegistryKind.String, "SwapEffectUpgradeEnable=0;");
        var lease = new CountingLease(true);
        pc.Lease = lease;
        var ops = new[] { Vrr, WindowsCatalog.Full.ById("display.windowed-optimizations-on")! };

        var outcomes = HeldBackEngine.Unguarded(pc, pc).Apply(ops, TestContext.Current.CancellationToken, new MemoryJournal());
        Assert.All(outcomes, o => Assert.Equal(WindowsOpStatus.Applied, o.Status));
        Assert.Equal(["apply"], pc.LeasePurposes);
        Assert.Equal(1, lease.Disposed);

        var dying = Pc();
        var held = new CountingLease(true);
        dying.Lease = held;
        dying.CrashAtWrite = 1;
        Assert.Throws<SimulatedCrash>(() => HeldBackEngine.Unguarded(dying, dying).Apply([Vrr], TestContext.Current.CancellationToken, new MemoryJournal()));
        Assert.Equal(1, held.Disposed); // released on the way out
    }

    [Fact]
    public void The_busy_outcomes_name_each_operation_once()
    {
        var busy = WindowsConfigurator.Busy([Vrr, Vrr], WriteLease.Busy("another window"));
        var only = Assert.Single(busy);
        Assert.Equal(Vrr.Id, only.OperationId);
        Assert.Equal(WindowsOpStatus.Failed, only.Status);
        Assert.Contains("another window", only.Detail, StringComparison.Ordinal);
    }
}

/// <summary>1.0 F0 (F0-01): where a recorded GPU setting or graphics token stands now. Every state, read only: nothing here writes, and Undo keeps its "changed since" rule.</summary>
public sealed class ChangeDriftTests
{
    private const string Value = @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings";

    private static GpuFeatureReading Nvidia(string? state, GpuAvailability availability = GpuAvailability.Available, GpuTarget target = GpuTarget.Gaming, bool? supported = true, string? reason = null) =>
        new(availability, "NVIDIA GeForce RTX 3080", 0, supported, null, null, null, target, null, state, null, reason);

    private static FakeWindows NvidiaPc()
    {
        var pc = new FakeWindows { DisplaySync = SyncFixtures.Met(GpuRoles.NvidiaVendorId) };
        pc.GpuValues["nvidia power-mode"] = Nvidia("absent");
        pc.GpuValues["nvidia low-latency"] = Nvidia("absent");
        pc.GpuValues["nvidia shader-cache-size"] = Nvidia("predefined:16384");
        pc.GpuValues["nvidia frame-limit"] = Nvidia("absent");
        pc.GpuValues["nvidia vsync"] = Nvidia("user:138888888");
        return pc;
    }

    private static SetupRun Run(params WindowsOpOutcome[] steps) =>
        SetupRun.Create("20261202T120000Z-windows-apply", "windows-apply", null, "2026-12-02T12:00:00Z", "2026-12-02T12:00:01Z", [], [], steps);

    private static (FakeWindows Pc, SetupRun Run) PowerApplied()
    {
        var pc = NvidiaPc();
        var outcome = HeldBackEngine.Unguarded(pc, pc).Apply([WindowsCatalog.Full.ById("gpu.nvidia-power-max")!], TestContext.Current.CancellationToken, new MemoryJournal()).Single();
        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        return (pc, Run(outcome));
    }

    private static ChangeDrift Only(FakeWindows pc, SetupRun run, DriftEvidence? evidence = null)
    {
        var writes = pc.WriteCalls;
        var drift = Assert.Single(ChangeDriftModel.ForRun(run, pc, WindowsCatalog.Default, evidence));
        Assert.Equal(writes, pc.WriteCalls); // reading drift never writes
        return drift;
    }

    [Fact]
    public void A_setting_as_mesura_left_it_reads_as_set()
    {
        var (pc, run) = PowerApplied();
        Assert.True(ChangeDriftModel.HasDriftableChanges(run));
        var drift = Only(pc, run);
        Assert.Equal(DriftState.AsSet, drift.State);
        Assert.Equal("user:1", drift.Live);
    }

    [Fact]
    public void Back_to_before_claims_no_cause_without_evidence_and_a_reset_only_with_it()
    {
        var (pc, run) = PowerApplied();
        pc.GpuValues["nvidia power-mode"] = Nvidia("absent");

        Assert.Equal(DriftState.BackToBefore, Only(pc, run).State);
        Assert.Equal(DriftState.BackToBefore, Only(pc, run, new DriftEvidence("581.57", "581.57")).State);
        Assert.Equal(DriftState.BackToBefore, Only(pc, run, new DriftEvidence(null, "581.57")).State);
        var reset = Only(pc, run, new DriftEvidence("581.57", "582.10"));
        Assert.Equal(DriftState.LikelyReset, reset.State);
        Assert.Contains("582.10", reset.English, StringComparison.Ordinal);
    }

    [Fact]
    public void A_third_value_is_changed_externally_and_undo_still_leaves_it_alone()
    {
        var (pc, run) = PowerApplied();
        pc.GpuValues["nvidia power-mode"] = Nvidia("user:3");

        Assert.Equal(DriftState.ChangedExternally, Only(pc, run).State);

        var undo = HeldBackEngine.Unguarded(pc, pc, WindowsCatalog.Default).Revert(run.WindowsSteps, new MemoryJournal()).Single();
        Assert.NotEqual(WindowsOpStatus.Reverted, undo.Status);
        Assert.Equal("user:3", pc.GpuValues["nvidia power-mode"].State);
    }

    public static TheoryData<string, DriftState> Unhappy => new()
    {
        { "unreadable", DriftState.Unreadable },
        { "no-adapter", DriftState.NoLongerApplicable },
        { "no-driver", DriftState.NoLongerSupported },
        { "not-gaming", DriftState.NoLongerApplicable },
        { "target-unknown", DriftState.Unreadable },
        { "not-base-profile", DriftState.NoLongerApplicable },
        { "unsupported", DriftState.NoLongerSupported },
        { "no-value", DriftState.Unreadable },
    };

    [Theory]
    [MemberData(nameof(Unhappy))]
    public void What_cant_be_read_or_no_longer_applies_is_never_turned_into_off_default_or_as_set(string kind, DriftState expected)
    {
        var (pc, run) = PowerApplied();
        pc.GpuValues["nvidia power-mode"] = kind switch
        {
            "unreadable" => GpuFeatureReading.None(GpuAvailability.Unreadable, "NVAPI could not be read."),
            "no-adapter" => GpuFeatureReading.None(GpuAvailability.NoAdapter),
            "no-driver" => GpuFeatureReading.None(GpuAvailability.NoDriver),
            "not-gaming" => Nvidia("user:1", target: GpuTarget.NotGaming),
            "target-unknown" => Nvidia("user:1", target: GpuTarget.Unknown),
            "not-base-profile" => Nvidia("user:1", reason: "nvidia-global-profile"),
            "unsupported" => Nvidia("user:1", supported: false),
            _ => Nvidia(null),
        };

        var drift = Only(pc, run);
        Assert.Equal(expected, drift.State);
        Assert.Null(drift.Live);
    }

    [Fact]
    public void A_record_it_cant_make_sense_of_is_unknown_never_an_exception()
    {
        var pc = NvidiaPc();
        var odd = new RecordedChange(ChangeKind.GpuFeature, "x", null, "20261202T1200000000000Z-gpu-nvidia", "power", null, "absent", "user:1", null);
        var unknownSetting = odd with { Name = "nvidia no-such-setting" };
        var noToken = new RecordedChange(ChangeKind.RegistryToken, "t", "HKCU", RegistryTokenSetting.DirectXPath, RegistryTokenSetting.DirectXValue, RegistryKind.String, null, "x", RegistryKind.String);

        Assert.Equal(DriftState.Unknown, ChangeDriftModel.Of("gpu.nvidia-power-max", odd, pc, WindowsCatalog.Default).State);
        Assert.Equal(DriftState.Unknown, ChangeDriftModel.Of("gpu.nvidia-power-max", unknownSetting, pc, WindowsCatalog.Default).State);
        Assert.Equal(DriftState.Unknown, ChangeDriftModel.Of("display.windowed-optimizations-on", noToken, pc, WindowsCatalog.Default).State);
        Assert.Empty(pc.Writes);
    }

    [Fact]
    public void An_undo_run_and_a_run_without_graphics_changes_have_no_drift()
    {
        var (pc, run) = PowerApplied();
        var undo = run with { Operation = "windows-revert" };
        Assert.False(ChangeDriftModel.HasDriftableChanges(undo));
        Assert.Empty(ChangeDriftModel.ForRun(undo, pc, WindowsCatalog.Default));

        var other = Run(new WindowsOpOutcome("x", "x", WindowsOpStatus.Applied, "", Activation.Immediate,
            [new RecordedChange(ChangeKind.Registry, "r", "HKCU", @"Software\X", "Y", RegistryKind.DWord, "0", "1", RegistryKind.DWord)]));
        Assert.False(ChangeDriftModel.HasDriftableChanges(other));
        Assert.Empty(ChangeDriftModel.ForRun(other, pc, WindowsCatalog.Default));
    }

    [Fact]
    public void The_variable_refresh_set_reports_conditions_that_no_longer_hold_and_never_from_an_unread_one()
    {
        var pc = NvidiaPc();
        var outcome = HeldBackEngine.Unguarded(pc, pc).Apply([WindowsCatalog.Full.ById("gpu.nvidia-vrr-set")!], TestContext.Current.CancellationToken, new MemoryJournal()).Single();
        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        var run = Run(outcome);

        var now = ChangeDriftModel.ForRun(run, pc, WindowsCatalog.Default);
        Assert.Equal(2, now.Count);
        Assert.All(now, d => Assert.Equal(DriftState.AsSet, d.State));
        Assert.All(now, d => Assert.Empty(d.Broken));

        // A second display: the set was written for one.
        pc.DisplaySync = pc.DisplaySync! with { Displays = [SyncFixtures.Display(), SyncFixtures.Display(output: @"\\.\DISPLAY2")] };
        var two = ChangeDriftModel.ForRun(run, pc, WindowsCatalog.Default);
        Assert.All(two, d => Assert.Equal(DriftState.ConditionsChanged, d.State));
        Assert.All(two, d => Assert.Contains(d.Broken, c => c.Code == ChangeDrift.ConditionSingleDisplay));

        // The display now runs at 120 Hz: the limit Mesura wrote for 144 Hz no longer matches.
        pc.DisplaySync = SyncFixtures.Met(GpuRoles.NvidiaVendorId, 120);
        var limit = ChangeDriftModel.ForRun(run, pc, WindowsCatalog.Default).Single(d => d.Change.Name == "nvidia frame-limit");
        Assert.Equal(DriftState.ConditionsChanged, limit.State);
        Assert.Contains(limit.Broken, c => c.Code == ChangeDrift.ConditionLimitMatches);

        // Nothing about the display can be read: the conditions are unread, and the state stays "as set", never "changed".
        pc.DisplaySync = null;
        var unread = ChangeDriftModel.ForRun(run, pc, WindowsCatalog.Default);
        Assert.All(unread, d => Assert.Equal(DriftState.AsSet, d.State));
        Assert.All(unread, d => Assert.NotEmpty(d.Unread));
        Assert.DoesNotContain(pc.Writes, w => !w.StartsWith("gpu nvidia", StringComparison.Ordinal)); // only the original apply wrote
    }

    [Fact]
    public void Amd_anti_lag_and_value_records_drift_the_same_way()
    {
        // Anti-Lag: the 0.6 on/off feature record.
        var pc = new FakeWindows { Gpu = new GpuFeatureReading(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, true, false, 0, null, GpuTarget.Gaming) };
        var antiLag = HeldBackEngine.Unguarded(pc, pc).Apply([WindowsCatalog.Full.ById("gpu.amd-anti-lag-on")!], TestContext.Current.CancellationToken, new MemoryJournal()).Single();
        Assert.Equal(WindowsOpStatus.Applied, antiLag.Status);
        var run = Run(antiLag);
        Assert.Equal(DriftState.AsSet, Only(pc, run).State);
        pc.Gpu = pc.Gpu! with { Enabled = false }; // e.g. the driver turned it off for a frame-rate target
        Assert.Equal(DriftState.BackToBefore, Only(pc, run).State);
        pc.Gpu = pc.Gpu! with { Enabled = null };
        Assert.Equal(DriftState.Unreadable, Only(pc, run).State);

        // SAM: a P6 value record (state words).
        var sam = new FakeWindows { DisplaySync = SyncFixtures.Met(GpuRoles.AmdVendorId) };
        sam.GpuValues["amd sam"] = new GpuFeatureReading(GpuAvailability.Available, "AMD Radeon RX 9070 XT", 0, true, null, null, null, GpuTarget.Gaming, null, "off");
        var samOn = HeldBackEngine.Unguarded(sam, sam).Apply([WindowsCatalog.Full.ById("gpu.amd-sam-on")!], TestContext.Current.CancellationToken, new MemoryJournal()).Single();
        Assert.Equal(WindowsOpStatus.Applied, samOn.Status);
        var samRun = Run(samOn);
        Assert.Equal(DriftState.AsSet, Only(sam, samRun).State);
        sam.GpuValues["amd sam"] = sam.GpuValues["amd sam"] with { Supported = false };
        Assert.Equal(DriftState.NoLongerSupported, Only(sam, samRun).State);
    }

    [Theory]
    [InlineData("SwapEffectUpgradeEnable=1;", DriftState.AsSet)]
    [InlineData("AutoHDREnable=1;SwapEffectUpgradeEnable=1;", DriftState.AsSet)]
    [InlineData("SwapEffectUpgradeEnable=0;", DriftState.BackToBefore)]
    [InlineData("SwapEffectUpgradeEnable=2;", DriftState.ChangedExternally)]
    [InlineData("garbage", DriftState.Unreadable)]
    [InlineData(null, DriftState.Unreadable)]
    public void A_graphics_token_drifts_by_its_own_token_only(string? later, DriftState expected)
    {
        var pc = new FakeWindows();
        pc.Registry[Value] = (RegistryKind.String, "SwapEffectUpgradeEnable=0;");
        var outcome = HeldBackEngine.Unguarded(pc, pc).Apply([WindowsCatalog.Full.ById("display.windowed-optimizations-on")!], TestContext.Current.CancellationToken, new MemoryJournal()).Single();
        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        if (later is null)
        {
            pc.Unreadable.Add(Value);
        }
        else
        {
            pc.Registry[Value] = (RegistryKind.String, later);
        }

        var writes = pc.WriteCalls;
        var drift = Assert.Single(ChangeDriftModel.ForRun(Run(outcome), pc, WindowsCatalog.Default));
        Assert.Equal(expected, drift.State);
        Assert.Equal(writes, pc.WriteCalls);
    }
}
