using Mesura.Core.Windows;

namespace Mesura.Core.Tests.Windows;

/// <summary>
/// 1.0 F4 (F4-03): <c>SwapEffectUpgradeCache</c> stays Windows-owned. Windows creates it in the same per-user string the first time the windowed-optimizations switch is toggled (HW-W1-2); what it
/// is for is not known, so Mesura never reads it for a decision, never writes it and never deletes it. Every path that writes or undoes a token keeps it exactly as Windows left it, including a
/// value Windows changed between Mesura's write and its undo. Pure: the token rules only.
/// </summary>
public sealed class F4SwapEffectCacheTests
{
    private const string Cache = "SwapEffectUpgradeCache";

    [Theory]
    [InlineData("SwapEffectUpgradeEnable=0;SwapEffectUpgradeCache=1;", "SwapEffectUpgradeEnable=1;SwapEffectUpgradeCache=1;")]
    [InlineData("SwapEffectUpgradeCache=7;SwapEffectUpgradeEnable=0;AutoHDREnable=1;", "SwapEffectUpgradeCache=7;SwapEffectUpgradeEnable=1;AutoHDREnable=1;")]
    [InlineData("SwapEffectUpgradeCache=1;", "SwapEffectUpgradeCache=1;VRROptimizeEnable=1;")]
    public void A_token_write_keeps_the_cache_token_where_and_as_windows_left_it(string before, string expected)
    {
        var key = before.Contains("SwapEffectUpgradeEnable", StringComparison.Ordinal) ? RegistryTokenSetting.WindowedOptimizations : RegistryTokenSetting.VariableRefreshRate;

        var plan = TokenWrite.PlanSet(before, key, "1");

        Assert.True(plan.CanWrite);
        Assert.Equal(expected, plan.NewRaw);
        Assert.Equal(TokenString.TryParse(before, out _)!.Get(Cache), TokenString.TryParse(plan.NewRaw, out _)!.Get(Cache));
    }

    [Fact]
    public void An_undo_after_windows_changed_the_cache_token_puts_back_only_mesuras_token_and_keeps_windows_cache_value()
    {
        const string Before = "SwapEffectUpgradeEnable=0;SwapEffectUpgradeCache=1;";
        const string Written = "SwapEffectUpgradeEnable=1;SwapEffectUpgradeCache=1;";
        const string WindowsSince = "SwapEffectUpgradeEnable=1;SwapEffectUpgradeCache=2;"; // Windows updated its own entry after Mesura's write

        var plan = TokenWrite.PlanUndo(WindowsSince, Written, RegistryTokenSetting.WindowedOptimizations, "1", new TokenBefore(Before, "0"));

        Assert.Equal(TokenUndoKind.RestoreTokenOnly, plan.Kind);
        Assert.Equal("SwapEffectUpgradeEnable=0;SwapEffectUpgradeCache=2;", plan.NewRaw); // the cache keeps Windows' newer value; it is never deleted or rolled back
        Assert.False(plan.DeleteValue);
    }

    [Fact]
    public void An_undo_with_nothing_changed_puts_the_whole_value_back_cache_included_byte_for_byte()
    {
        const string Before = "SwapEffectUpgradeEnable=0;SwapEffectUpgradeCache=1;";
        const string Written = "SwapEffectUpgradeEnable=1;SwapEffectUpgradeCache=1;";

        var plan = TokenWrite.PlanUndo(Written, Written, RegistryTokenSetting.WindowedOptimizations, "1", new TokenBefore(Before, "0"));

        Assert.Equal((TokenUndoKind.RestoreWholeValue, Before), (plan.Kind, plan.NewRaw));
    }

    [Fact]
    public void The_cache_token_is_no_token_mesura_may_write_and_no_default_mesura_governs()
    {
        Assert.False(RegistryTokenSetting.Allowed.ContainsKey(Cache));
        Assert.False(RegistryTokenSetting.IsAllowed("HKCU", RegistryTokenSetting.DirectXPath, RegistryTokenSetting.DirectXValue, Cache, "1"));
        Assert.DoesNotContain(Cache, TokenDefaults.Governed);
        Assert.DoesNotContain(WindowsCatalog.Full.Operations.Concat(WindowsCatalog.Retired.Operations).SelectMany(o => o.RegistryTokens), t => t.Key.Equals(Cache, StringComparison.OrdinalIgnoreCase));
    }
}
