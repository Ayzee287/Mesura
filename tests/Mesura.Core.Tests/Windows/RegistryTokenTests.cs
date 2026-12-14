using Mesura.Core.Setup;
using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// 1.0 P5, the token primitive (research 04 E.2, spike P0-D): the strict parser and the write and undo rules, ported from the 15 spike checks, plus the record trust rule.
/// Pure: no registry is touched.
/// </summary>
public sealed class TokenStringTests
{
    private const string Key = RegistryTokenSetting.WindowedOptimizations;

    // The 15 checks of the research spike (spikes\GraphicsSpikes\TokenString.cs), one for one.

    [Fact]
    public void Spike_1_2_an_absent_value_gets_exactly_the_one_token_and_undo_deletes_the_value_again()
    {
        var p = TokenWrite.PlanSet(null, Key, "1");
        Assert.True(p.CanWrite);
        Assert.Equal("SwapEffectUpgradeEnable=1;", p.NewRaw);

        var u = TokenWrite.PlanUndo(p.NewRaw, p.NewRaw, Key, "1", p.Before);
        Assert.Equal(TokenUndoKind.RestoreWholeValue, u.Kind);
        Assert.True(u.DeleteValue); // deleted, not left as an empty string
    }

    [Fact]
    public void Spike_3_4_unknown_and_unrelated_tokens_are_kept_in_order_and_undo_restores_the_string_byte_for_byte()
    {
        const string Existing = "VRROptimizeEnable=0;AutoHDREnable=1;FutureToken=abc;";
        var p = TokenWrite.PlanSet(Existing, Key, "1");
        Assert.Equal("VRROptimizeEnable=0;AutoHDREnable=1;FutureToken=abc;SwapEffectUpgradeEnable=1;", p.NewRaw);

        var u = TokenWrite.PlanUndo(p.NewRaw, p.NewRaw, Key, "1", p.Before);
        Assert.Equal(Existing, u.NewRaw);
        Assert.False(u.DeleteValue);
    }

    [Fact]
    public void Spike_5_an_in_place_replacement_keeps_a_missing_trailing_separator()
    {
        Assert.Equal("SwapEffectUpgradeEnable=1;VRROptimizeEnable=1", TokenWrite.PlanSet("SwapEffectUpgradeEnable=0;VRROptimizeEnable=1", Key, "1").NewRaw);
    }

    [Fact]
    public void Spike_6_the_key_is_matched_without_regard_to_case_and_keeps_its_spelling()
    {
        Assert.Equal("swapeffectupgradeenable=1;", TokenWrite.PlanSet("swapeffectupgradeenable=0;", Key, "1").NewRaw);
    }

    [Fact]
    public void Spike_7_a_token_already_at_the_value_is_not_written()
    {
        var p = TokenWrite.PlanSet("SwapEffectUpgradeEnable=1;", Key, "1");
        Assert.False(p.CanWrite);
        Assert.True(p.AlreadySet);
        Assert.Null(p.Problem);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("A=1;A=2;")]
    [InlineData("A=1;=2;")]
    [InlineData("A B=1;")]
    [InlineData("A=1=2;")]
    public void Spike_8_to_12_a_malformed_or_ambiguous_value_is_refused_and_never_rewritten(string bad)
    {
        var p = TokenWrite.PlanSet(bad, Key, "1");
        Assert.False(p.CanWrite);
        Assert.False(p.AlreadySet);
        Assert.NotNull(p.Problem);
    }

    [Fact]
    public void Spike_13_a_later_change_to_another_token_survives_undo()
    {
        var p = TokenWrite.PlanSet("VRROptimizeEnable=0;", Key, "1");
        var u = TokenWrite.PlanUndo("VRROptimizeEnable=1;SwapEffectUpgradeEnable=1;", p.NewRaw, Key, "1", p.Before);
        Assert.Equal(TokenUndoKind.RestoreTokenOnly, u.Kind);
        Assert.Equal("VRROptimizeEnable=1;", u.NewRaw);
    }

    [Fact]
    public void Spike_14_a_later_change_to_mesuras_own_token_is_not_overwritten_by_undo()
    {
        var p = TokenWrite.PlanSet("VRROptimizeEnable=0;", Key, "1");
        Assert.Equal(TokenUndoKind.Skip, TokenWrite.PlanUndo("VRROptimizeEnable=0;SwapEffectUpgradeEnable=0;", p.NewRaw, Key, "1", p.Before).Kind);
    }

    [Fact]
    public void Spike_15_a_value_that_became_unparseable_is_left_alone_on_undo()
    {
        var p = TokenWrite.PlanSet("VRROptimizeEnable=0;", Key, "1");
        Assert.Equal(TokenUndoKind.Skip, TokenWrite.PlanUndo("not;parseable", p.NewRaw, Key, "1", p.Before).Kind);
    }

    // Beyond the spike.

    [Theory]
    [InlineData(";")]
    [InlineData("A=1;;")]
    [InlineData("=1;")]
    [InlineData("Ключ=1;")]
    public void More_forms_the_parser_refuses(string bad) => Assert.Null(TokenString.TryParse(bad, out _));

    [Fact]
    public void An_empty_existing_value_is_not_the_same_as_no_value_and_undo_gives_back_the_empty_string()
    {
        var p = TokenWrite.PlanSet("", Key, "1");
        Assert.Equal("SwapEffectUpgradeEnable=1;", p.NewRaw);
        var u = TokenWrite.PlanUndo(p.NewRaw, p.NewRaw, Key, "1", p.Before);
        Assert.Equal("", u.NewRaw);
        Assert.False(u.DeleteValue);
    }

    [Fact]
    public void A_token_only_undo_that_leaves_nothing_where_there_was_no_value_deletes_it()
    {
        // Mesura wrote "SwapEffectUpgradeEnable=1;" into no value; something rewrote it without the trailing ';'.
        var u = TokenWrite.PlanUndo("SwapEffectUpgradeEnable=1", "SwapEffectUpgradeEnable=1;", Key, "1", new TokenBefore(null, null));
        Assert.Equal(TokenUndoKind.RestoreTokenOnly, u.Kind);
        Assert.True(u.DeleteValue);
        Assert.Null(u.NewRaw);
    }

    [Fact]
    public void A_token_only_undo_puts_back_the_previous_token_value()
    {
        var u = TokenWrite.PlanUndo("SwapEffectUpgradeEnable=1;AutoHDREnable=1;", "SwapEffectUpgradeEnable=1;", Key, "1", new TokenBefore("SwapEffectUpgradeEnable=0;", "0"));
        Assert.Equal("SwapEffectUpgradeEnable=0;AutoHDREnable=1;", u.NewRaw);
    }

    [Fact]
    public void A_record_is_consistent_only_when_its_two_strings_differ_in_its_own_token_alone()
    {
        Assert.True(TokenWrite.IsConsistent("AutoHDREnable=1;", "AutoHDREnable=1;SwapEffectUpgradeEnable=1;", Key, null, "1", out _));
        Assert.True(TokenWrite.IsConsistent(null, "SwapEffectUpgradeEnable=1;", Key, null, "1", out _));
        Assert.True(TokenWrite.IsConsistent("SwapEffectUpgradeEnable=1;", null, Key, "1", null, out _)); // the record of an undo that deleted the value

        Assert.False(TokenWrite.IsConsistent(null, "AutoHDREnable=1;SwapEffectUpgradeEnable=1;", Key, null, "1", out var p1), p1); // would add Auto HDR
        Assert.False(TokenWrite.IsConsistent("AutoHDREnable=0;", "AutoHDREnable=1;SwapEffectUpgradeEnable=1;", Key, null, "1", out _));
        Assert.False(TokenWrite.IsConsistent("A=1;B=2;", "B=2;A=1;SwapEffectUpgradeEnable=1;", Key, null, "1", out _)); // reordered
        Assert.False(TokenWrite.IsConsistent(null, "SwapEffectUpgradeEnable=1;", Key, "0", "1", out _));             // the "before" token isn't in the string
        Assert.False(TokenWrite.IsConsistent(null, "SwapEffectUpgradeEnable=2;", Key, null, "1", out _));
        Assert.False(TokenWrite.IsConsistent(null, "garbage", Key, null, "1", out _));
        Assert.False(TokenWrite.IsConsistent(null, "SwapEffectUpgradeEnable=1;", "Bad Key", null, "1", out _));
        Assert.False(TokenWrite.IsConsistent(null, null, Key, null, null, out _));                                    // nothing changes
        Assert.False(TokenWrite.IsConsistent("x=1;", "x=1;SwapEffectUpgradeEnable=1;", Key, "a;b", "1", out _));        // a value the format can't hold
    }
}

/// <summary>
/// 1.0 P5, the two Windows graphics token operations in the catalog and the engine: journal-first write, exact undo, recovery, refusal on anything not understood, preservation of every
/// other token (Auto HDR included), and the OD-3/OD-4/OD-5 exclusions. Against the in-memory Windows and journal: model validation, not a test on a real Windows installation (HW-W1).
/// </summary>
public sealed class RegistryTokenEngineTests
{
    private const string Value = @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences\DirectXUserGlobalSettings";
    private const string Windowed = "display.windowed-optimizations-on";
    private const string Vrr = "display.windows-vrr-on";

    /// <summary>1.0 F0 (F4-01): windowed optimizations explicitly off beside another token. The write and undo mechanics are tested from here; a missing entry is TokenDefaultTests'.</summary>
    private const string ExplicitOff = "AutoHDREnable=1;SwapEffectUpgradeEnable=0;";

    private static WindowsOperation Op(string id) => WindowsCatalog.Full.ById(id)!;

    private static WindowsOpOutcome Apply(FakeWindows pc, string id, IChangeJournal? journal = null) =>
        HeldBackEngine.Unguarded(pc, pc).Apply([Op(id)], TestContext.Current.CancellationToken, journal ?? new MemoryJournal()).Single();

    private static WindowsOpOutcome Revert(FakeWindows pc, WindowsOpOutcome step, WindowsCatalog? trusted = null) =>
        HeldBackEngine.Unguarded(pc, pc, trusted ?? WindowsCatalog.Default).Revert([step], new MemoryJournal()).Single();

    private static FakeWindows Pc(string? raw)
    {
        // 1.0 P6: Windows' variable refresh switch needs a display with variable refresh on (policy 11 §3); this PC has one.
        var pc = new FakeWindows { DisplaySync = SyncFixtures.Met(Mesura.Core.GpuControl.GpuRoles.NvidiaVendorId) };
        if (raw is not null)
        {
            pc.Registry[Value] = (RegistryKind.String, raw);
        }

        return pc;
    }

    // The catalog.

    [Fact]
    public void Both_operations_are_held_back_from_the_product_and_built_in_for_validation()
    {
        Assert.Null(WindowsCatalog.Default.ById(Windowed));
        Assert.Null(WindowsCatalog.Default.ById(Vrr));
        Assert.NotNull(WindowsCatalog.WithheldById(Windowed));
        Assert.NotNull(WindowsCatalog.WithheldById(Vrr));
        Assert.Null(WindowsCatalog.WithheldById("display.graphics-defaults")); // only held-back entries
    }

    [Theory]
    [InlineData(Windowed, RegistryTokenSetting.WindowedOptimizations, 22000)]
    [InlineData(Vrr, RegistryTokenSetting.VariableRefreshRate, 18362)]
    public void Each_operation_sets_one_token_to_on_and_nothing_else(string id, string token, int minBuild)
    {
        var op = Op(id);
        var setting = Assert.Single(op.RegistryTokens);
        Assert.Equal(new RegistryTokenSetting("HKCU", RegistryTokenSetting.DirectXPath, RegistryTokenSetting.DirectXValue, token, "1"), setting);
        Assert.Empty(op.Registry);
        Assert.Empty(op.GpuSettings);
        Assert.True(op.Applicable);
        Assert.True(op.PerUser);
        Assert.False(op.NeedsElevation);
        Assert.False(op.MachineWide);
        Assert.Equal(minBuild, op.MinBuild);
        Assert.Equal(ValueBasis.Community, op.Basis);     // the storage is not documented by Microsoft, and HW-W1 hasn't run: not "verified"
        Assert.Equal(OperationBenefit.Unverified, op.Evidence);
        Assert.Equal(Confirmation.Stored, op.Confirmation);
    }

    [Fact]
    public void The_product_levels_name_neither_operation_while_they_are_held_back_and_p6_places_them_as_researched()
    {
        // OD-5: held back until HW-W1, so the product's levels and presets don't name them.
        Assert.All(WindowsCatalog.Default.Presets, p => Assert.DoesNotContain(p.OperationIds.Concat(p.OptionalIds), id => id is Windowed or Vrr));
        Assert.All(Mesura.Core.Profiles.OptimizationProfiles.Default.Profiles.SelectMany(p => p.Entries), e => Assert.DoesNotContain(e.OperationId, new[] { Windowed, Vrr }));

        // 1.0 P6 (research 07-I, policy 11): windowed optimizations in Reference and Maximum, the VRR switch in Maximum only, both as default entries once released.
        var full = Mesura.Core.Profiles.OptimizationProfiles.Full;
        Assert.Contains(Windowed, full.ById("recommended-gaming")!.DefaultIds);
        Assert.DoesNotContain(Vrr, full.ById("recommended-gaming")!.DefaultIds.Concat(full.ById("recommended-gaming")!.OptionalIds));
        Assert.Contains(Windowed, full.ById("maximum-performance")!.DefaultIds);
        Assert.Contains(Vrr, full.ById("maximum-performance")!.DefaultIds);
        Assert.Contains(DeviceRequirement.AnyVrrActive, Op(Vrr).Requirements);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void Windows_variable_refresh_switch_is_not_for_a_pc_without_variable_refresh_on_and_unknown_when_unread(bool? enabled)
    {
        var pc = Pc(null);
        pc.DisplaySync = pc.DisplaySync! with { Vrr = SyncFixtures.Vrr("NVIDIA", (@"\\.\DISPLAY1", true, enabled)) };

        var outcome = Apply(pc, Vrr);

        Assert.Equal(enabled is null ? WindowsOpStatus.Unknown : WindowsOpStatus.Inapplicable, outcome.Status);
        Assert.Empty(pc.Writes);
        if (enabled is false)
        {
            Assert.Equal(Mesura.Core.Profiles.PlanReason.DisplayNotVrr, WindowsEvaluator.Evaluate(Op(Vrr), pc).ReasonCode);
        }
    }

    private static string Catalog(string tokenJson, string extra = "") => $$"""
        { "kind": "Mesura.WindowsCatalog", "schemaVersion": 5, "operations": [ {
          "id": "x.token", "name": "x", "description": "x", "risk": "userPreference", {{extra}}
          "registryToken": [ {{tokenJson}} ] } ] }
        """;

    [Theory]
    [InlineData("""{ "hive": "HKCU", "path": "Software\\Microsoft\\DirectX\\UserGpuPreferences", "name": "DirectXUserGlobalSettings", "key": "AutoHDREnable", "value": "1" }""", "OD-4")]
    [InlineData("""{ "hive": "HKCU", "path": "Software\\Microsoft\\DirectX\\UserGpuPreferences", "name": "DirectXUserGlobalSettings", "key": "autohdrenable", "value": "0" }""", "OD-4")]
    [InlineData("""{ "hive": "HKCU", "path": "Software\\Microsoft\\DirectX\\UserGpuPreferences", "name": "DirectXUserGlobalSettings", "key": "SwapEffectUpgradeEnable", "value": "0" }""", "isn't one")]
    [InlineData("""{ "hive": "HKCU", "path": "Software\\Microsoft\\DirectX\\UserGpuPreferences", "name": "DirectXUserGlobalSettings", "key": "SwapEffectUpgradeEnable", "value": 1 }""", "")]
    [InlineData("""{ "hive": "HKCU", "path": "Software\\Microsoft\\DirectX\\UserGpuPreferences", "name": "DirectXUserGlobalSettings", "key": "GpuPreference", "value": "2" }""", "isn't one")]
    [InlineData("""{ "hive": "HKLM", "path": "Software\\Microsoft\\DirectX\\UserGpuPreferences", "name": "DirectXUserGlobalSettings", "key": "VRROptimizeEnable", "value": "1" }""", "isn't one")]
    [InlineData("""{ "hive": "HKCU", "path": "Software\\Microsoft\\Windows\\CurrentVersion\\Run", "name": "x", "key": "VRROptimizeEnable", "value": "1" }""", "isn't one")]
    [InlineData("""{ "hive": "HKCU", "path": "Software\\Microsoft\\DirectX\\UserGpuPreferences", "name": "C:\\Games\\game.exe", "key": "VRROptimizeEnable", "value": "1" }""", "isn't one")]
    public void An_edited_catalog_cannot_write_auto_hdr_another_token_another_value_or_another_place(string token, string reason)
    {
        var e = Assert.ThrowsAny<Exception>(() => WindowsCatalog.Parse(Catalog(token)));
        Assert.True(e is FormatException, e.GetType().Name);
        Assert.Contains(reason, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_token_operation_holds_only_tokens_each_once()
    {
        const string Token = """{ "hive": "HKCU", "path": "Software\\Microsoft\\DirectX\\UserGpuPreferences", "name": "DirectXUserGlobalSettings", "key": "VRROptimizeEnable", "value": "1" }""";
        Assert.Throws<FormatException>(() => WindowsCatalog.Parse(Catalog(Token, """ "registry": [ { "hive": "HKCU", "path": "Software\\X", "name": "Y", "type": "dword", "value": "1" } ], """)));
        Assert.Throws<FormatException>(() => WindowsCatalog.Parse(Catalog(Token + ", " + Token)));
        Assert.Single(WindowsCatalog.Parse(Catalog(Token), includeWithheld: true).Operations.Single().RegistryTokens);   // the declaration rules; the product refuses it (HeldBackWriterBoundaryTests)
    }

    // Reading (evaluation), unsupported cases.

    [Theory]
    [InlineData("SwapEffectUpgradeEnable=0;", "0", OperationState.NotApplied)]
    [InlineData("AutoHDREnable=1;SwapEffectUpgradeEnable=0;", "0", OperationState.NotApplied)]
    [InlineData("SwapEffectUpgradeEnable=1;AutoHDREnable=1;", "1", OperationState.Applied)]
    public void The_state_is_the_token_as_read(string? raw, string current, OperationState state)
    {
        var e = WindowsEvaluator.Evaluate(Op(Windowed), Pc(raw));
        Assert.Equal(state, e.State);
        Assert.Equal(current, Assert.Single(e.Items).Current);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("SwapEffectUpgradeEnable=0;SwapEffectUpgradeEnable=1;")]
    [InlineData("A B=1;")]
    public void A_value_in_a_form_mesura_does_not_understand_is_unknown_and_nothing_is_written(string raw)
    {
        var pc = Pc(raw);
        Assert.Equal(OperationState.Unknown, WindowsEvaluator.Evaluate(Op(Windowed), pc).State);

        var outcome = Apply(pc, Windowed);
        Assert.Equal(WindowsOpStatus.Unknown, outcome.Status);
        Assert.Empty(pc.Writes);
        Assert.Equal(raw, pc.Registry[Value].Value);
    }

    [Fact]
    public void A_value_of_another_type_is_unknown_and_nothing_is_written()
    {
        var pc = new FakeWindows();
        pc.Registry[Value] = (RegistryKind.DWord, "1");
        Assert.Equal(WindowsOpStatus.Unknown, Apply(pc, Windowed).Status);

        pc.Registry[Value] = (RegistryKind.String, "SwapEffectUpgradeEnable=0;");
        pc.ExpandKeys.Add(Value); // REG_EXPAND_SZ reads without a kind
        Assert.Equal(WindowsOpStatus.Unknown, Apply(pc, Windowed).Status);
        Assert.Empty(pc.Writes);
    }

    [Fact]
    public void A_value_that_cannot_be_read_is_unknown_and_nothing_is_written()
    {
        var pc = new FakeWindows();
        pc.Unreadable.Add(Value);
        Assert.Equal(WindowsOpStatus.Unknown, Apply(pc, Vrr).Status);
        Assert.Empty(pc.Writes);
    }

    [Fact]
    public void An_older_windows_than_the_switch_needs_is_not_for_this_pc()
    {
        var pc = Pc(null);
        pc.Build = 19045; // Windows 10 22H2: no optimizations for windowed games
        Assert.Equal(WindowsOpStatus.Inapplicable, Apply(pc, Windowed).Status);
        Assert.Empty(pc.Writes);
    }

    [Fact]
    public void Per_user_values_of_an_unresolved_user_are_never_written()
    {
        var pc = Pc(null);
        pc.User = new UserContext(null, "", "No signed-in user could be found.");
        Assert.Equal(WindowsOpStatus.Blocked, Apply(pc, Vrr).Status);
        Assert.Empty(pc.Writes);
    }

    // Writing.

    [Fact]
    public void Into_no_value_it_writes_the_one_token_journal_first_and_undo_deletes_value_and_key()
    {
        // The VRR switch: a token whose missing entry F4-01 doesn't govern (the windowed-optimizations default rule is in TokenDefaultTests).
        var pc = Pc(null);
        var engine = HeldBackEngine.Unguarded(pc, pc);
        var stateWhenJournaled = new List<string?>();
        var journal = new MemoryJournal { OnRecord = _ => stateWhenJournaled.Add(pc.Registry.TryGetValue(Value, out var v) ? v.Value : null) };

        var outcome = engine.Apply([Op(Vrr)], TestContext.Current.CancellationToken, journal).Single();

        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        Assert.Equal([null], stateWhenJournaled);                      // journaled before the value existed
        Assert.Equal("VRROptimizeEnable=1;", pc.Registry[Value].Value);
        var change = Assert.Single(outcome.Changes);
        Assert.Equal(ChangeKind.RegistryToken, change.Kind);
        Assert.Null(change.Before);
        Assert.Equal("VRROptimizeEnable=1;", change.After);
        Assert.Equal((RegistryTokenSetting.VariableRefreshRate, (string?)null, "1"), (change.Token, change.TokenBefore, change.TokenAfter));
        Assert.True(change.KeyCreated);
        Assert.Equal(pc.User.Sid, change.UserSid);
        Assert.Equal(["<none> -> VRROptimizeEnable=1;"], pc.Replacements); // compare-and-set: it must still be absent

        var reverted = Revert(pc, outcome);
        Assert.Equal(WindowsOpStatus.Reverted, reverted.Status);
        Assert.False(pc.Registry.ContainsKey(Value));
        Assert.False(pc.KeyExists("HKCU", @"Software\Microsoft\DirectX\UserGpuPreferences"));
    }

    [Fact]
    public void Every_other_token_is_kept_auto_hdr_included_and_undo_gives_the_string_back_byte_for_byte()
    {
        const string Existing = "AutoHDREnable=1;VRROptimizeEnable=0;SwapEffectUpgradeEnable=0;FutureToken=a b c;GpuPreference=2;";
        var pc = Pc(Existing);

        var outcome = Apply(pc, Windowed);

        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        Assert.Equal("AutoHDREnable=1;VRROptimizeEnable=0;SwapEffectUpgradeEnable=1;FutureToken=a b c;GpuPreference=2;", pc.Registry[Value].Value);
        Assert.Single(pc.Writes); // one value, nothing else
        Assert.Equal(WindowsOpStatus.Reverted, Revert(pc, outcome).Status);
        Assert.Equal(Existing, pc.Registry[Value].Value);
    }

    [Fact]
    public void Already_on_reports_already_applied_and_writes_nothing()
    {
        var pc = Pc("VRROptimizeEnable=1;");
        var outcome = Apply(pc, Vrr);
        Assert.Equal(WindowsOpStatus.AlreadyApplied, outcome.Status);
        Assert.Empty(pc.Writes);
        Assert.Empty(outcome.Changes);
    }

    [Fact]
    public void A_change_another_program_makes_between_the_reading_and_the_write_is_never_overwritten()
    {
        var pc = Pc("VRROptimizeEnable=0;SwapEffectUpgradeEnable=0;");
        pc.BeforeReplace = () => pc.Registry[Value] = (RegistryKind.String, "VRROptimizeEnable=1;SwapEffectUpgradeEnable=0;"); // Settings, in between

        var outcome = Apply(pc, Windowed);

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Contains("changed since", outcome.Detail, StringComparison.Ordinal);
        Assert.Equal("VRROptimizeEnable=1;SwapEffectUpgradeEnable=0;", pc.Registry[Value].Value); // the other program's choice stays
        Assert.Empty(outcome.Changes);                                    // nothing was made, so nothing is claimed or kept
        Assert.Empty(pc.Replacements);
    }

    [Fact]
    public void A_write_windows_refuses_changes_nothing_and_keeps_no_record()
    {
        var pc = Pc(ExplicitOff);
        pc.RefuseWrite.Add(Value);

        var outcome = Apply(pc, Windowed);

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Empty(outcome.Changes);
        Assert.Equal(ExplicitOff, pc.Registry[Value].Value);
    }

    [Fact]
    public void A_journal_that_cannot_keep_the_change_stops_the_write()
    {
        var pc = Pc(ExplicitOff);
        var outcome = Apply(pc, Windowed, new MemoryJournal { FailAt = 1 });

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Contains("undo information", outcome.Detail, StringComparison.Ordinal);
        Assert.Empty(pc.Writes);
        Assert.Equal(ExplicitOff, pc.Registry[Value].Value);
    }

    [Fact]
    public void A_value_windows_does_not_keep_fails_and_is_not_reported_as_applied()
    {
        var pc = Pc(ExplicitOff);
        pc.Protected.Add(Value); // the write "succeeds" and nothing changes, as with a policy-owned value

        var outcome = Apply(pc, Windowed);

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Contains("didn't keep", outcome.Detail, StringComparison.Ordinal);
        Assert.Empty(outcome.Changes);
    }

    [Fact]
    public void A_write_that_took_effect_and_then_failed_is_put_back()
    {
        var pc = Pc(ExplicitOff);
        pc.FailAfterWrite.Add(Value);

        var outcome = Apply(pc, Windowed);

        Assert.Equal(WindowsOpStatus.Failed, outcome.Status);
        Assert.Contains("put back", outcome.Detail, StringComparison.Ordinal);
        Assert.Equal(ExplicitOff, pc.Registry[Value].Value);
    }

    [Fact]
    public void The_two_operations_run_together_each_on_its_own_token()
    {
        var pc = Pc(ExplicitOff);
        Assert.Empty(WindowsConfigurator.Conflicts([Op(Windowed), Op(Vrr)], pc));

        var outcomes = HeldBackEngine.Unguarded(pc, pc).Apply([Op(Windowed), Op(Vrr)], TestContext.Current.CancellationToken, new MemoryJournal());

        Assert.All(outcomes, o => Assert.Equal(WindowsOpStatus.Applied, o.Status));
        Assert.Equal("AutoHDREnable=1;SwapEffectUpgradeEnable=1;VRROptimizeEnable=1;", pc.Registry[Value].Value);

        // Undone newest first, each from the string it left: both whole-value restores, back to exactly what was there.
        var reverted = HeldBackEngine.Unguarded(pc, pc, WindowsCatalog.Default).Revert(outcomes, new MemoryJournal());
        Assert.All(reverted, o => Assert.Equal(WindowsOpStatus.Reverted, o.Status));
        Assert.Equal(ExplicitOff, pc.Registry[Value].Value);
    }

    [Fact]
    public void A_write_of_the_whole_string_conflicts_with_a_token_write()
    {
        var whole = WindowsCatalog.Parse("""
            { "kind": "Mesura.WindowsCatalog", "schemaVersion": 5, "operations": [ {
              "id": "x.whole", "name": "x", "description": "x", "risk": "userPreference",
              "registry": [ { "hive": "HKCU", "path": "Software\\Microsoft\\DirectX\\UserGpuPreferences", "name": "DirectXUserGlobalSettings", "type": "string", "value": "VRROptimizeEnable=0;" } ] } ] }
            """).Operations.Single();
        Assert.NotEmpty(WindowsConfigurator.Conflicts([Op(Vrr), whole]));
    }

    // Undo.

    [Fact]
    public void Undo_after_another_token_changed_puts_back_only_mesuras_token()
    {
        var pc = Pc("VRROptimizeEnable=0;SwapEffectUpgradeEnable=0;");
        var outcome = Apply(pc, Windowed);
        pc.Registry[Value] = (RegistryKind.String, "VRROptimizeEnable=1;SwapEffectUpgradeEnable=1;AutoHDREnable=1;"); // Settings, later

        var reverted = Revert(pc, outcome);

        Assert.Equal(WindowsOpStatus.Reverted, reverted.Status);
        Assert.Equal("VRROptimizeEnable=1;SwapEffectUpgradeEnable=0;AutoHDREnable=1;", pc.Registry[Value].Value);
        var record = Assert.Single(reverted.Changes); // the undo's own record says exactly what it wrote
        Assert.Equal("VRROptimizeEnable=1;SwapEffectUpgradeEnable=1;AutoHDREnable=1;", record.Before);
        Assert.Equal("VRROptimizeEnable=1;SwapEffectUpgradeEnable=0;AutoHDREnable=1;", record.After);
        Assert.Equal(("1", "0"), (record.TokenBefore, record.TokenAfter));
    }

    [Theory]
    [InlineData("SwapEffectUpgradeEnable=2;")]
    [InlineData("VRROptimizeEnable=0;")]
    [InlineData("garbage;")]
    public void Undo_leaves_alone_a_token_changed_since_or_a_value_no_longer_understood(string later)
    {
        var pc = Pc("VRROptimizeEnable=0;SwapEffectUpgradeEnable=0;");
        var outcome = Apply(pc, Windowed);
        pc.Registry[Value] = (RegistryKind.String, later);
        var writes = pc.Writes.Count;

        Assert.Equal(WindowsOpStatus.RevertSkipped, Revert(pc, outcome).Status);
        Assert.Equal(later, pc.Registry[Value].Value);
        Assert.Equal(writes, pc.Writes.Count);
    }

    [Fact]
    public void Undo_of_the_undo_applies_the_token_again()
    {
        var pc = Pc("AutoHDREnable=1;");
        var outcome = Apply(pc, Vrr);
        var undo = Revert(pc, outcome);
        Assert.Equal("AutoHDREnable=1;", pc.Registry[Value].Value);

        Assert.Equal(WindowsOpStatus.Reverted, Revert(pc, undo).Status);
        Assert.Equal("AutoHDREnable=1;VRROptimizeEnable=1;", pc.Registry[Value].Value);
    }

    [Fact]
    public void Undo_works_from_the_built_in_declaration_while_the_operation_is_held_back()
    {
        // The product's catalog doesn't list it (held back): the undo still trusts its built-in declaration (WindowsCatalog.WithheldById).
        var pc = Pc("SwapEffectUpgradeEnable=0;");
        var outcome = Apply(pc, Windowed);
        Assert.Equal(WindowsOpStatus.Applied, outcome.Status);
        Assert.Null(WindowsCatalog.Default.ById(Windowed));

        Assert.Equal(WindowsOpStatus.Reverted, Revert(pc, outcome, WindowsCatalog.Default).Status);
        Assert.Equal("SwapEffectUpgradeEnable=0;", pc.Registry[Value].Value);
    }

    public static TheoryData<string> CraftedRecords => new()
    {
        "auto-hdr-added", "other-token-dropped", "other-location", "other-token-name", "auto-hdr-token", "before-token-mismatch",
    };

    [Theory]
    [MemberData(nameof(CraftedRecords))]
    public void An_edited_history_record_is_refused_before_anything_is_written(string kind)
    {
        var pc = Pc("SwapEffectUpgradeEnable=1;");
        var genuine = new RecordedChange(ChangeKind.RegistryToken, "t", "HKCU", RegistryTokenSetting.DirectXPath, RegistryTokenSetting.DirectXValue, RegistryKind.String,
            null, "SwapEffectUpgradeEnable=1;", RegistryKind.String, UserSid: pc.User.Sid, Token: RegistryTokenSetting.WindowedOptimizations, TokenBefore: null, TokenAfter: "1");
        var crafted = kind switch
        {
            "auto-hdr-added" => genuine with { Before = "AutoHDREnable=1;" },                    // a whole-value undo would add Auto HDR (OD-4)
            "other-token-dropped" => genuine with { After = "SwapEffectUpgradeEnable=1;", Before = "X=1;" },
            "other-location" => genuine with { Path = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "x" },
            "other-token-name" => genuine with { Token = "GpuPreference" },
            "auto-hdr-token" => genuine with { Token = RegistryTokenSetting.AutoHdr, After = "AutoHDREnable=1;" },
            _ => genuine with { TokenBefore = "0" },
        };
        var step = new WindowsOpOutcome(Windowed, "x", WindowsOpStatus.Applied, "", Activation.Immediate, [crafted]);

        var reverted = Revert(pc, step);

        Assert.Equal(WindowsOpStatus.Blocked, reverted.Status);
        Assert.Empty(pc.Writes);
        Assert.Equal("SwapEffectUpgradeEnable=1;", pc.Registry[Value].Value);

        // The engine refuses it even without a trusted catalog (the tests' synthetic path): the record must be one Mesura could have made.
        if (kind is "auto-hdr-added" or "other-token-dropped" or "before-token-mismatch")
        {
            var untrusted = HeldBackEngine.Unguarded(pc, pc).Revert([step], new MemoryJournal()).Single();
            Assert.Equal(WindowsOpStatus.Failed, untrusted.Status);
            Assert.Empty(pc.Writes);
        }
    }

    [Fact]
    public void A_per_user_change_of_another_user_is_not_undone()
    {
        var pc = Pc(null);
        var outcome = Apply(pc, Vrr);
        pc.User = new UserContext("S-1-5-21-9-9-9-1002", "someone-else", "", ProcessIsUser: true);

        Assert.Equal(WindowsOpStatus.Blocked, Revert(pc, outcome).Status);
        Assert.Equal("VRROptimizeEnable=1;", pc.Registry[Value].Value);
    }

    // Recovery.

    [Fact]
    public void A_run_that_died_before_the_write_is_recovered_as_not_made_and_one_that_died_after_as_in_place()
    {
        // Died at the write: the journal holds the change, the value is as before.
        var pc = Pc(ExplicitOff);
        pc.CrashAtWrite = 1;
        var journal = new MemoryJournal();
        Assert.Throws<SimulatedCrash>(() => Apply(pc, Windowed, journal));
        var entry = Assert.Single(RunJournal.Parse(journal.Text)!.Entries);
        Assert.Equal(ChangeKind.RegistryToken, entry.Change.Kind);
        Assert.Equal((RegistryTokenSetting.WindowedOptimizations, "1"), (entry.Change.Token, entry.Change.TokenAfter)); // the token fields survive the journal
        var engine = HeldBackEngine.Unguarded(pc, pc);
        Assert.Equal(ChangeState.NotMade, engine.Check(entry.Change));

        // Written, then the process died before the run was recorded: in place, so it can be undone.
        pc.CrashAtWrite = null;
        pc.Registry[Value] = (RegistryKind.String, entry.Change.After!);
        Assert.Equal(ChangeState.InPlace, engine.Check(entry.Change));

        // Another token changed since: still in place (only the token would be put back). The token itself changed, or an unreadable form: neither.
        pc.Registry[Value] = (RegistryKind.String, "AutoHDREnable=0;SwapEffectUpgradeEnable=1;");
        Assert.Equal(ChangeState.InPlace, engine.Check(entry.Change));
        pc.Registry[Value] = (RegistryKind.String, "AutoHDREnable=1;SwapEffectUpgradeEnable=2;");
        Assert.Equal(ChangeState.Other, engine.Check(entry.Change));
        pc.Registry[Value] = (RegistryKind.String, "garbage");
        Assert.Equal(ChangeState.Other, engine.Check(entry.Change));
        pc.Unreadable.Add(Value);
        Assert.Equal(ChangeState.Other, engine.Check(entry.Change));
    }

    [Fact]
    public void A_recovered_run_is_undone_exactly()
    {
        var pc = Pc("AutoHDREnable=1;");
        var journal = new MemoryJournal();
        Apply(pc, Vrr, journal);
        var run = RunJournal.Recover(RunJournal.Parse(journal.Text)!, HeldBackEngine.Unguarded(pc, pc).Check, null, "2026-11-27T20:00:00.0000000Z", out _);

        var step = Assert.Single(run!.WindowsSteps);
        Assert.Equal(WindowsOpStatus.Reverted, Revert(pc, step).Status);
        Assert.Equal("AutoHDREnable=1;", pc.Registry[Value].Value);
    }

    [Fact]
    public void The_token_fields_survive_the_history_file()
    {
        var pc = Pc("SwapEffectUpgradeEnable=0;");
        var outcome = Apply(pc, Windowed);
        var run = SetupRun.Create("20261127T200000Z-windows-apply", "windows-apply", null, "2026-11-27T20:00:00Z", "2026-11-27T20:00:01Z", [], [], [outcome]);

        var back = Assert.Single(SetupRun.FromJson(run.ToJson()).WindowsSteps).Changes.Single();
        Assert.Equal(outcome.Changes.Single(), back);
    }
}
