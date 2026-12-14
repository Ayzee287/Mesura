using Mesura.Core.GpuControl;
using Mesura.Core.Tests.Windows;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.NvidiaF2;

/// <summary>
/// 1.0 F2 (F2-01, F2-02, F2-03 pure rules): the conditional OD-1 disclosure, the whole-set undo of NVIDIA's variable-refresh set with its one-half warning (policy 11 §6), and the per-game rules
/// (classification in a game's profile, exact restore, trust, the lookup's status meanings). Pure: an in-memory Windows and hand-made records only.
/// </summary>
public sealed class F2NvidiaTests
{
    private static WindowsOperation Op(string id) => WindowsCatalog.Full.ById(id)!;

    private static GpuFeatureReading Nvidia(string? state) =>
        new(GpuAvailability.Available, "NVIDIA GeForce RTX 3080", 0, true, null, null, null, GpuTarget.Gaming, null, state);

    private static FakeWindows NvidiaPc(string power = "absent", string latency = "absent")
    {
        var pc = new FakeWindows { DisplaySync = SyncFixtures.Met(GpuRoles.NvidiaVendorId) };
        pc.GpuValues["nvidia power-mode"] = Nvidia(power);
        pc.GpuValues["nvidia low-latency"] = Nvidia(latency);
        pc.GpuValues["nvidia shader-cache-size"] = Nvidia("predefined:16384");
        pc.GpuValues["nvidia frame-limit"] = Nvidia("absent");
        pc.GpuValues["nvidia vsync"] = Nvidia("user:138888888");
        return pc;
    }

    private static NvidiaChangeRecord Record(string id, string setting, uint requested, GpuChangeStatus status, string profile = NvidiaChangeRecord.BaseProfile, string? application = null) =>
        new(id, DateTimeOffset.UtcNow, setting, DrsSettings.ByKey(setting)!.Id, profile, null, requested, DrsSettingState.Absent, status, null, null, null, application);

    // ---- F2-01: the OD-1 disclosure only where a value set outside Mesura is replaced ---------------------------------------------------------------------------

    [Theory]
    [InlineData("user:3", true)]          // a .nip import or NVIDIA Control Panel
    [InlineData("predefined:5", true)]    // NVIDIA's predefined value
    [InlineData("absent", false)]         // nothing set: nothing outside Mesura is replaced
    [InlineData("inherited:5", false)]    // from another profile: the Base Profile holds nothing of its own
    [InlineData("user:1", false)]         // already Mesura's value: nothing is written
    public void The_disclosure_follows_the_state_from_before(string state, bool shown)
    {
        var evaluation = WindowsEvaluator.Evaluate(Op("gpu.nvidia-power-max"), NvidiaPc(power: state));

        var replaced = OutsideValues.Replaced(evaluation, []);

        Assert.Equal(shown ? ["nvidia power-mode"] : [], replaced);
    }

    [Fact]
    public void A_value_mesura_wrote_itself_is_not_called_one_set_outside_mesura()
    {
        // Low Latency holds 3, which Mesura wrote earlier (the record's newest state is applied): replacing it is no OD-1 case.
        var evaluation = WindowsEvaluator.Evaluate(Op("gpu.nvidia-low-latency-on"), NvidiaPc(latency: "user:3"));
        NvidiaChangeRecord?[] mine = [Record("20261201T0100000000000Z-gpu-nvidia", "low-latency", 3, GpuChangeStatus.Applied)];

        Assert.Empty(OutsideValues.Replaced(evaluation, mine));
        Assert.Equal(["nvidia low-latency"], OutsideValues.Replaced(evaluation, []));
    }

    [Fact]
    public void A_value_mesura_wrote_and_put_back_since_counts_as_outside_again()
    {
        var evaluation = WindowsEvaluator.Evaluate(Op("gpu.nvidia-low-latency-on"), NvidiaPc(latency: "user:3"));
        NvidiaChangeRecord?[] history =
        [
            Record("20261201T0100000000000Z-gpu-nvidia", "low-latency", 3, GpuChangeStatus.Applied),
            Record("20261202T0100000000000Z-gpu-nvidia", "low-latency", 3, GpuChangeStatus.Reverted),  // newest: Mesura put it back; the 3 now is someone else's
        ];

        Assert.Equal(["nvidia low-latency"], OutsideValues.Replaced(evaluation, history));
    }

    [Fact]
    public void An_untrustworthy_or_game_record_never_hides_the_disclosure()
    {
        var evaluation = WindowsEvaluator.Evaluate(Op("gpu.nvidia-low-latency-on"), NvidiaPc(latency: "user:3"));
        NvidiaChangeRecord?[] records =
        [
            null,
            Record("20261201T0100000000000Z-gpu-nvidia", "low-latency", 3, GpuChangeStatus.Applied, "Example Game", @"C:\Games\x.exe"),   // a game's profile, not the Base Profile
            Record("20261201T0200000000000Z-gpu-amd", "low-latency", 3, GpuChangeStatus.Applied),                                           // not an NVIDIA id
        ];

        Assert.Equal(["nvidia low-latency"], OutsideValues.Replaced(evaluation, records));
    }

    [Fact]
    public void The_evaluation_carries_the_raw_state_words_the_disclosure_needs()
    {
        var item = Assert.Single(WindowsEvaluator.Evaluate(Op("gpu.nvidia-power-max"), NvidiaPc(power: "user:3")).Items);

        Assert.Equal(("nvidia power-mode", "user:3", "user:1"), (item.Setting, item.RawState, item.RawDesired));
    }

    [Fact]
    public void Non_nvidia_and_unread_items_raise_no_disclosure()
    {
        var pc = NvidiaPc();
        pc.GpuValues["nvidia power-mode"] = Nvidia(null);   // unread

        Assert.Empty(OutsideValues.Replaced(WindowsEvaluator.Evaluate(Op("gpu.nvidia-power-max"), pc), []));
        Assert.DoesNotContain("nvidia power-mode", OutsideValues.Replaced(WindowsEvaluator.Evaluate(Op("gpu.nvidia-shader-cache-unlimited"), NvidiaPc()), []));
    }

    [Theory]
    [InlineData("absent", DrsStateKind.Absent, null)]
    [InlineData("user:7", DrsStateKind.UserValue, 7u)]
    [InlineData("predefined:5", DrsStateKind.PredefinedHere, 5u)]
    [InlineData("inherited:2", DrsStateKind.Inherited, 2u)]
    public void State_words_parse_to_states(string word, DrsStateKind kind, uint? value)
    {
        var state = OutsideValues.ParseState(word)!;
        Assert.Equal((kind, value), (state.Kind, state.Value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("on")]
    [InlineData("user:")]
    [InlineData("user:-1")]
    [InlineData("other:3")]
    public void Anything_else_is_no_state(string? word) => Assert.Null(OutsideValues.ParseState(word));

    // ---- F2-02: the variable-refresh set is undone whole; one half alone is said ------------------------------------------------------------------------------

    private static WindowsOpOutcome ApplySet(FakeWindows pc) =>
        HeldBackEngine.Unguarded(pc, pc).Apply([Op("gpu.nvidia-vrr-set")], TestContext.Current.CancellationToken, new MemoryJournal()).Single();

    private static WindowsOpOutcome Revert(FakeWindows pc, WindowsOpOutcome step) =>
        HeldBackEngine.Unguarded(pc, pc, WindowsCatalog.Default).Revert([step], new MemoryJournal()).Single();

    [Fact]
    public void The_whole_set_goes_back_exactly_with_no_warning()
    {
        var pc = NvidiaPc();
        var applied = ApplySet(pc);
        Assert.Equal(2, applied.Changes.Count);

        var reverted = Revert(pc, applied);

        Assert.Equal(WindowsOpStatus.Reverted, reverted.Status);
        Assert.Equal(2, reverted.Changes.Count);
        Assert.Equal("absent", pc.GpuValues["nvidia frame-limit"].State);
        Assert.Equal("user:138888888", pc.GpuValues["nvidia vsync"].State);
        Assert.Null(VrrSetUndo.HalfLeft(applied.Changes, reverted.Changes));
        Assert.DoesNotContain("variable-refresh set", reverted.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void When_only_the_limit_goes_back_vsync_left_on_alone_is_said()
    {
        var pc = NvidiaPc();
        var applied = ApplySet(pc);
        pc.GpuValues["nvidia vsync"] = Nvidia("user:1"); // changed since: V-Sync stays as the user set it

        var reverted = Revert(pc, applied);

        Assert.Equal(VrrSetUndo.Vsync, VrrSetUndo.HalfLeft(applied.Changes, reverted.Changes));
        Assert.Contains(VrrSetUndo.English(VrrSetUndo.Vsync), reverted.Detail, StringComparison.Ordinal);
        Assert.Contains("latency", reverted.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void When_only_vsync_goes_back_the_limit_left_alone_is_said()
    {
        var pc = NvidiaPc();
        var applied = ApplySet(pc);
        pc.GpuValues["nvidia frame-limit"] = Nvidia("user:100"); // a .nip import changed the limit since

        var reverted = Revert(pc, applied);

        Assert.Equal(VrrSetUndo.FrameLimit, VrrSetUndo.HalfLeft(applied.Changes, reverted.Changes));
        Assert.Contains(VrrSetUndo.English(VrrSetUndo.FrameLimit), reverted.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_set_whose_record_holds_one_half_is_no_half_undo()
    {
        var limitOnly = new RecordedChange(ChangeKind.GpuFeature, "frame limit", null, "id-gpu-nvidia", VrrSetUndo.FrameLimit, null, "absent", "user:138");

        Assert.Null(VrrSetUndo.HalfLeft([limitOnly], []));
        Assert.Null(VrrSetUndo.HalfLeft([limitOnly], [limitOnly]));
    }

    // ---- F2-03: the pure per-game rules ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, false, DrsStateKind.UserValue)]
    [InlineData(0, true, DrsStateKind.PredefinedHere)]
    [InlineData(1, false, DrsStateKind.Inherited)]   // global
    [InlineData(2, false, DrsStateKind.Inherited)]   // Base: in a game's profile this is inherited, unlike on the Base Profile itself
    [InlineData(3, true, DrsStateKind.Inherited)]    // driver default
    public void In_a_games_profile_only_its_own_location_is_here(int location, bool predefined, DrsStateKind kind)
    {
        var state = DrsRules.Classify(new DrsRawReading(0, 0, location, predefined, 5), gameProfile: true, out _)!;

        Assert.Equal(kind, state.Kind);
        if (location == 2)
        {
            Assert.Equal(DrsStateKind.UserValue, DrsRules.Classify(new DrsRawReading(0, 0, 2, false, 5), out _)!.Kind); // on the Base Profile itself, location 2 is "here"
        }
    }

    [Fact]
    public void An_inherited_value_is_restored_when_inherited_again_whatever_the_other_profile_holds_now()
    {
        var before = new DrsSettingState(DrsStateKind.Inherited, 2, 2);

        Assert.True(DrsRules.IsRestored(new DrsSettingState(DrsStateKind.Inherited, 3, 2), before, gameProfile: true));
        Assert.False(DrsRules.IsRestored(DrsSettingState.User(2), before, gameProfile: true));
        Assert.False(DrsRules.IsRestored(new DrsSettingState(DrsStateKind.Inherited, 3, 1), before, gameProfile: false)); // the Base Profile keeps its exact rule
    }

    [Theory]
    [InlineData(0, NvidiaGameProfileKind.Found)]
    [InlineData(-166, NvidiaGameProfileKind.NoProfile)]
    [InlineData(-182, NvidiaGameProfileKind.Ambiguous)]
    [InlineData(-170, NvidiaGameProfileKind.Unreadable)]
    [InlineData(-163, NvidiaGameProfileKind.Unreadable)]
    [InlineData(-1, NvidiaGameProfileKind.Unreadable)]
    public void Only_ok_finds_a_profile_and_no_status_ever_means_create(int status, NvidiaGameProfileKind kind) =>
        Assert.Equal(kind, NvidiaGameProfiles.KindOf(status));

    [Theory]
    [InlineData(@"C:\Games\Game\game.exe", true)]
    [InlineData(@"\\server\share\game.exe", true)]
    [InlineData("game.exe", false)]
    [InlineData(@"Games\game.exe", false)]
    [InlineData(@"C:\Games\game.bat", false)]
    [InlineData(@"C:\Games\ga?e.exe", false)]
    [InlineData(null, false)]
    public void Only_a_full_exe_path_is_asked_about(string? path, bool full) => Assert.Equal(full, NvidiaGameProfiles.IsFullExePath(path));

    [Fact]
    public void Per_game_offers_only_power_mode_and_low_latency()
    {
        Assert.Equal(["power-mode", "low-latency"], DrsSettings.PerGame.Select(s => s.Key));
        Assert.Null(DrsSettings.PerGameByKey("frame-limit"));
        Assert.Null(DrsSettings.PerGameByKey("vsync"));
        Assert.Null(DrsSettings.PerGameByKey("shader-cache-size"));
    }

    [Fact]
    public void A_per_game_record_is_trusted_only_in_its_own_shape()
    {
        const string id = "20261204T0300000000000Z-gpu-nvidia";
        Assert.True(DrsRules.IsTrustworthy(Record(id, "power-mode", 1, GpuChangeStatus.Applied, "Example", @"C:\Games\x.exe"), out _, out _));
        Assert.False(DrsRules.IsTrustworthy(Record(id, "frame-limit", 100, GpuChangeStatus.Applied, "Example", @"C:\Games\x.exe"), out _, out _));
        Assert.False(DrsRules.IsTrustworthy(Record(id, "power-mode", 1, GpuChangeStatus.Applied, "Example"), out _, out var noPath));
        Assert.Contains("Base Profile", noPath, StringComparison.Ordinal);
        Assert.False(DrsRules.IsTrustworthy(Record(id, "power-mode", 1, GpuChangeStatus.Applied, NvidiaChangeRecord.BaseProfile, @"C:\Games\x.exe"), out _, out _));
        Assert.False(DrsRules.IsTrustworthy(Record(id, "power-mode", 1, GpuChangeStatus.Applied, "Bad\nName", @"C:\Games\x.exe"), out _, out _));
        Assert.True(DrsRules.IsTrustworthy(Record(id, "power-mode", 1, GpuChangeStatus.Applied), out _, out _));
    }

    [Fact]
    public void An_engine_journal_entry_naming_a_per_game_record_is_left_alone_by_recovery()
    {
        const string id = "20261204T0300000000000Z-gpu-nvidia";
        var json = Record(id, "power-mode", 1, GpuChangeStatus.Written, "Example", @"C:\Games\x.exe").ToJson();
        var change = new RecordedChange(ChangeKind.GpuFeature, "power", null, id, "nvidia power-mode", null, "absent", "user:1");

        var settlement = RecoverySettlement.Settle(change, json, "20261204T040000Z");

        Assert.Equal(VendorSettlementOutcome.Mismatch, settlement.Outcome);
    }

    [Fact]
    public void Per_game_validation_is_model_verified_and_names_hw_n6()
    {
        var entry = GraphicsValidation.NvidiaPerGame;

        Assert.Equal(ValidationStatus.ModelVerified, entry.Status);
        Assert.False(entry.ValidatedInThisVersion);
        Assert.Equal("HW-N6", entry.Procedure);
        Assert.Same(entry, GraphicsValidation.For("gpu.nvidia-per-game"));
        Assert.DoesNotContain(entry, GraphicsValidation.Entries);   // not a catalog operation, in no level
        Assert.Null(WindowsCatalog.Full.ById(entry.OperationId));
        Assert.True(GraphicsValidation.CommandLineWriteHeldBack("nvidia", "power-mode") == !Mesura.Core.Support.Experimental.Enabled(Mesura.Core.Support.Experimental.GraphicsNvidia));
    }
}
